import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { page } from 'vitest/browser';
import { setupSettingsPage, flushSettings } from './testing/settings-page-harness';
import { SettingsDispatchComponent } from './dispatch/settings-dispatch';
import { SettingsWorkerImageComponent } from './worker-image/settings-worker-image';
import { SettingsWorkerEnvironmentComponent } from './worker-environment/settings-worker-environment';
import { SettingsClaudeCodeComponent } from './claude-code/settings-claude-code';
import { SettingsProviderHostsComponent } from './provider-hosts/settings-provider-hosts';

const PAGES: readonly { name: string; component: Type<unknown> }[] = [
  { name: 'Dispatch', component: SettingsDispatchComponent },
  { name: 'Worker image', component: SettingsWorkerImageComponent },
  { name: 'Worker environment', component: SettingsWorkerEnvironmentComponent },
  { name: 'Claude Code', component: SettingsClaudeCodeComponent },
  { name: 'Provider hosts', component: SettingsProviderHostsComponent },
];

/** The 1.5rem --fd-spacing-xl at the 16px root font size. */
const GAP_ABOVE_SAVE = 24;

async function render(component: Type<unknown>): Promise<HTMLElement> {
  const { fixture, httpMock } = setupSettingsPage(component);
  fixture.detectChanges();
  flushSettings(httpMock);
  fixture.detectChanges();
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

function saveButtons(el: HTMLElement): HTMLButtonElement[] {
  return Array.from(el.querySelectorAll<HTMLButtonElement>('.general-settings__save-btn'));
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('general settings Save placement', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => {
    TestBed.inject(HttpTestingController).match(() => true);
    TestBed.resetTestingModule();
    await page.viewport(original.width, original.height);
  });

  for (const { name, component } of PAGES) {
    for (const width of [360, 1280]) {
      it(`puts each ${name} Save ${GAP_ABOVE_SAVE}px below the content above it, at its card's bottom left, at ${width}px`, async () => {
        // Arrange
        await page.viewport(width, 900);

        // Act
        const el = await render(component);

        // Assert
        const saves = saveButtons(el);
        expect(saves.length).toBeGreaterThan(0);
        for (const save of saves) {
          const footer = save.closest('.general-settings__save-footer')!;
          const card = save.closest('.general-settings__section')!;
          const above = footer.previousElementSibling!;
          const saveBox = save.getBoundingClientRect();
          const cardStyle = getComputedStyle(card);
          expect(saveBox.top - above.getBoundingClientRect().bottom).toBeCloseTo(GAP_ABOVE_SAVE, 0);
          expect(saveBox.left - card.getBoundingClientRect().left).toBeCloseTo(
            parseFloat(cardStyle.borderLeftWidth) + parseFloat(cardStyle.paddingLeft),
            0,
          );
        }
      });
    }
  }

  it('puts the error and success messages directly above Save once they show', async () => {
    // Arrange
    await page.viewport(1280, 900);
    const { fixture, httpMock, service } = setupSettingsPage(SettingsDispatchComponent);
    fixture.detectChanges();
    flushSettings(httpMock);
    fixture.detectChanges();
    await fixture.whenStable();
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateWorkerLimits(4, 60);
    httpMock.expectOne('/api/settings/limits').flush({ maxConcurrent: 4 }, { status: 500, statusText: 'Server Error' });
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    const save = saveButtons(el)[0];
    const error = save.closest('.general-settings__save-footer')!.querySelector('.general-settings__save-error')!;

    // Assert
    expect(consoleError).toHaveBeenCalled();
    expect(error.textContent?.trim()).not.toBe('');
    expect(save.getBoundingClientRect().top - error.getBoundingClientRect().bottom).toBeCloseTo(8, 0);
  });
});
