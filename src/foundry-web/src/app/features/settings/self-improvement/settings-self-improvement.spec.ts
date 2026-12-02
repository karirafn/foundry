import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { vi } from 'vitest';
import { SettingsService } from '../../../core/services/settings.service';
import { SystemSignalRService } from '../../../core/services/system-signalr.service';
import { RateBudgetService } from '../../../core/services/rate-budget.service';
import { AccountService } from '../accounts/account.service';
import { RepositoryService } from '../repositories/repository.service';
import {
  API_KEY_RESPONSE,
  flushSettings,
  mockRateBudgetService,
  mockSystemSignalR,
} from '../testing/settings-page-harness';
import { SettingsSelfImprovementComponent } from './settings-self-improvement';

const REPO_ID = '11111111-1111-1111-1111-111111111111';

async function setup(
  settings: object = {
    ...API_KEY_RESPONSE,
    selfImprovementEnabled: false,
    foundryRepositoryId: null,
  },
) {
  TestBed.configureTestingModule({
    imports: [SettingsSelfImprovementComponent],
    providers: [
      SettingsService,
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: SystemSignalRService, useValue: mockSystemSignalR },
      { provide: RateBudgetService, useValue: mockRateBudgetService },
      {
        provide: AccountService,
        useValue: {
          loadAccounts: () => Promise.resolve('loaded'),
          accounts: signal([{ id: 'acc-1' }]),
          loadError: signal(null),
        },
      },
      {
        provide: RepositoryService,
        useValue: {
          loadAllRepositories: vi.fn(() => Promise.resolve('loaded')),
          repositories: signal([{ id: REPO_ID, slug: 'acme/foundry' }]),
          loadError: signal(null),
        },
      },
    ],
  });
  const service = TestBed.inject(SettingsService);
  service.loadSettings();
  const httpMock = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(SettingsSelfImprovementComponent);
  fixture.detectChanges();
  flushSettings(httpMock, settings);
  await fixture.whenStable();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, httpMock, el, component: fixture.componentInstance };
}

function saveButton(el: HTMLElement, label: string): HTMLButtonElement {
  return el.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!;
}

describe('SettingsSelfImprovementComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('shows the saved switch as a labelled switch', async () => {
    // Act
    const { el } = await setup({
      ...API_KEY_RESPONSE,
      selfImprovementEnabled: true,
      foundryRepositoryId: null,
    });

    // Assert
    const toggle = el.querySelector<HTMLInputElement>('#selfImprovementEnabled')!;
    expect(toggle.checked).toBe(true);
    expect(toggle.getAttribute('role')).toBe('switch');
    expect(toggle.closest('label')?.textContent).toContain('Self-improvement');
  });

  it('saves the switch with PUT /api/settings/self-improvement', async () => {
    // Arrange
    const { fixture, httpMock, el, component } = await setup();
    const toggle = el.querySelector<HTMLInputElement>('#selfImprovementEnabled')!;
    const save = saveButton(el, 'Save self-improvement setting');
    const disabledBeforeChange = save.disabled;
    toggle.checked = true;
    toggle.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    const dirty = component.hasUnsavedChanges();

    // Act
    save.click();
    const req = httpMock.expectOne('/api/settings/self-improvement');
    req.flush({ ...API_KEY_RESPONSE, selfImprovementEnabled: true, foundryRepositoryId: null });
    await fixture.whenStable();

    // Assert
    expect(disabledBeforeChange).toBe(true);
    expect(dirty).toBe(true);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ enabled: true });
    expect(el.textContent).toContain('Self-improvement setting saved successfully');
    expect(component.hasUnsavedChanges()).toBe(false);
  });

  it('lists None and the monitored repositories, with the saved one selected', async () => {
    // Act
    const { el } = await setup({
      ...API_KEY_RESPONSE,
      selfImprovementEnabled: false,
      foundryRepositoryId: REPO_ID,
    });

    // Assert
    const select = el.querySelector<HTMLSelectElement>('#foundryRepositoryId')!;
    expect(Array.from(select.options).map((o) => o.textContent?.trim())).toEqual(['None', 'acme/foundry']);
    expect(select.value).toBe(REPO_ID);
    expect(el.querySelector('label[for="foundryRepositoryId"]')?.textContent?.trim()).toBe(
      'Foundry repository',
    );
  });

  it('saves the chosen repository id, and null for None', async () => {
    // Arrange
    const { fixture, httpMock, el } = await setup();
    const select = el.querySelector<HTMLSelectElement>('#foundryRepositoryId')!;

    // Act
    select.value = REPO_ID;
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    saveButton(el, 'Save Foundry repository').click();
    const setReq = httpMock.expectOne('/api/settings/foundry-repository');
    setReq.flush({
      ...API_KEY_RESPONSE,
      selfImprovementEnabled: false,
      foundryRepositoryId: REPO_ID,
    });
    await fixture.whenStable();
    select.value = '';
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    saveButton(el, 'Save Foundry repository').click();
    const clearReq = httpMock.expectOne('/api/settings/foundry-repository');
    clearReq.flush({
      ...API_KEY_RESPONSE,
      selfImprovementEnabled: false,
      foundryRepositoryId: null,
    });

    // Assert
    expect(setReq.request.body).toEqual({ repositoryId: REPO_ID });
    expect(clearReq.request.body).toEqual({ repositoryId: null });
  });

  it('shows the problem detail when a save is rejected', async () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock, el } = await setup();
    const select = el.querySelector<HTMLSelectElement>('#foundryRepositoryId')!;
    select.value = REPO_ID;
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();

    // Act
    saveButton(el, 'Save Foundry repository').click();
    httpMock
      .expectOne('/api/settings/foundry-repository')
      .flush(
        { detail: 'The repository is not monitored' },
        { status: 400, statusText: 'Bad Request' },
      );
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('#foundry-repository-error')?.textContent?.trim()).toBe(
      'The repository is not monitored',
    );
    expect(consoleError).toHaveBeenCalled();
  });

  it('keeps a saved repository that is no longer monitored selectable', async () => {
    // Act
    const { el } = await setup({
      ...API_KEY_RESPONSE,
      selfImprovementEnabled: false,
      foundryRepositoryId: 'gone',
    });

    // Assert
    const select = el.querySelector<HTMLSelectElement>('#foundryRepositoryId')!;
    expect(Array.from(select.options).map((o) => o.textContent?.trim())).toEqual([
      'None',
      'acme/foundry',
      'Unknown repository',
    ]);
    expect(select.value).toBe('gone');
  });
});
