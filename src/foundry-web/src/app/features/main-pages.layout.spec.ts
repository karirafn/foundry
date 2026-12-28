import { Component, Type, input, signal } from '@angular/core';
import { NgComponentOutlet } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideLocationMocks } from '@angular/common/testing';
import { provideRouter } from '@angular/router';
import { NEVER, Subject } from 'rxjs';
import { page } from 'vitest/browser';
import { IssueSignalRService } from '../core/services/issue-signalr.service';
import { WorkerSignalRService } from '../core/services/worker-signalr.service';
import { SettingsService } from '../core/services/settings.service';
import { DispatchService } from '../core/services/dispatch.service';
import { DispatchCapacityService } from '../core/services/dispatch-capacity.service';
import { AuditStatusService } from '../core/services/audit-status.service';
import { provideFakeConnectionGate } from '../core/testing/fake-connection-gate';
import { provideFakeHubs } from '../core/testing/fake-hub-transport';
import { AccountService } from './settings/accounts/account.service';
import { RepositoryService } from './settings/repositories/repository.service';
import { AuditScheduleService } from './suggestions/audit-strip/audit-schedule.service';
import { SuggestionCountService } from './suggestions/suggestion-count.service';
import { FakeSuggestionSignalR, provideFakeSuggestionSignalR } from './suggestions/testing/fake-suggestion-signalr';
import { BoardPageComponent } from './board/board-page/board-page';
import { HistoryPageComponent } from './issues/history-page/history-page';
import { SuggestionsPageComponent } from './suggestions/suggestions-page/suggestions-page';
import { StatisticsPageComponent } from './statistics/statistics-page/statistics-page';
import { SettingsLayoutComponent } from './settings/settings-layout/settings-layout';

// Stands in for the shell: the top bar, then the scrolling main the routed page renders in, as in shell.html.
@Component({
  selector: 'fd-main-pages-layout-host',
  imports: [NgComponentOutlet],
  template: `<div style="height: 56px">Top bar</div>
    <main class="main"><ng-container *ngComponentOutlet="page()" /></main>`,
})
class ShellHostComponent {
  readonly page = input.required<Type<unknown>>();
}

const PAGES: ReadonlyArray<readonly [string, Type<unknown>]> = [
  ['Board', BoardPageComponent],
  ['History', HistoryPageComponent],
  ['Suggestions', SuggestionsPageComponent],
  ['Statistics', StatisticsPageComponent],
  ['Settings', SettingsLayoutComponent],
];

function configure(): void {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideLocationMocks(),
      provideFakeConnectionGate(),
      provideFakeHubs(),
      provideFakeSuggestionSignalR(new FakeSuggestionSignalR()),
      {
        provide: SettingsService,
        useValue: {
          loading: signal(false),
          loadError: signal(null),
          loadSettings: () => Promise.resolve('loaded'),
          settings: signal({ selfImprovementEnabled: true }),
        },
      },
      {
        provide: IssueSignalRService,
        useValue: { on: () => {}, off: () => {}, onReconnected: () => {}, connectionStatus: () => 'connected' },
      },
      {
        provide: WorkerSignalRService,
        useValue: {
          activeAgentCount: signal(0),
          activityForIssue: () => null,
          agentActivityForIssue: () => null,
          agentActivityForRun: () => null,
          roleRuns: signal([]),
          connectionStatus: signal('connected'),
          streamLog: () => new Subject<string>(),
        },
      },
      {
        provide: DispatchCapacityService,
        useValue: { capacity: signal(null), loadError: signal(null), load: () => Promise.resolve('loaded') },
      },
      { provide: AccountService, useValue: { loadAccounts: () => Promise.resolve('loaded'), accounts: signal([]) } },
      {
        provide: RepositoryService,
        useValue: { repositories: signal([]), loadAllRepositories: () => Promise.resolve('loaded') },
      },
      {
        provide: DispatchService,
        useValue: {
          isDispatchPaused: signal(false),
          usageLimitResetsAt: signal(null),
          pausedHosts: signal([]),
          pausing: signal(false),
          resuming: signal(false),
          pauseResumeError: signal(null),
        },
      },
      { provide: SuggestionCountService, useValue: { pendingCount: signal(0) } },
      { provide: AuditScheduleService, useValue: { runNow: () => NEVER } },
      { provide: AuditStatusService, useValue: { schedule: signal(null), lastAudit: signal(null) } },
    ],
  });
}

async function render(width: number, component: Type<unknown>): Promise<HTMLElement> {
  await page.viewport(width, 900);
  await document.fonts.load('16px FdLayoutTest');
  configure();
  const fixture = TestBed.createComponent(ShellHostComponent);
  fixture.componentRef.setInput('page', component);
  await fixture.whenStable();
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function offsets(host: HTMLElement): { left: number; top: number } {
  const main = (host.querySelector('.main') as HTMLElement).getBoundingClientRect();
  const h1 = (host.querySelector('h1') as HTMLElement).getBoundingClientRect();
  return { left: h1.left - main.left, top: h1.top - main.top };
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('main page frame', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it.each(PAGES)('starts the %s heading 24px from the left and 24px below the top bar at 1440px', async (_, component) => {
    const host = await render(1440, component);

    expect(offsets(host)).toEqual({ left: 24, top: 24 });
  });

  it.each(PAGES)('starts the %s heading 16px from the left and 16px below the top bar at 390px', async (_, component) => {
    const host = await render(390, component);

    expect(offsets(host)).toEqual({ left: 16, top: 16 });
  });

  it.each(PAGES)('leaves 24px between the %s header and what follows it', async (_, component) => {
    const host = await render(1440, component);
    const header = host.querySelector('h1')!.closest('header') as HTMLElement;
    const next = header.nextElementSibling as HTMLElement;

    expect(next.getBoundingClientRect().top - header.getBoundingClientRect().bottom).toBe(24);
  });

  it('keeps Pause all on one line beside the Board heading, aligned with its top, at 390px', async () => {
    const host = await render(390, BoardPageComponent);
    const button = host.querySelector('.dispatch-controls__toggle-btn') as HTMLElement;
    const h1 = host.querySelector('h1') as HTMLElement;
    const box = button.getBoundingClientRect();

    expect(button.textContent?.trim()).toBe('Pause all');
    expect(button.scrollWidth).toBeLessThanOrEqual(button.clientWidth);
    expect(box.height).toBe(32);
    expect(box.top).toBe(h1.getBoundingClientRect().top);
  });

  it('starts the Settings menu at the frame edge and keeps the content column at most 800px wide', async () => {
    const host = await render(1440, SettingsLayoutComponent);
    const h1 = (host.querySelector('h1') as HTMLElement).getBoundingClientRect();
    const nav = (host.querySelector('nav') as HTMLElement).getBoundingClientRect();
    const content = (host.querySelector('.settings-layout__content') as HTMLElement).getBoundingClientRect();

    expect(nav.left).toBe(h1.left);
    expect(content.width).toBe(800);
  });
});
