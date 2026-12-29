import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Component, signal, WritableSignal } from '@angular/core';
import { Router, Routes, provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Subject } from 'rxjs';
import { ShellComponent } from './shell';
import { shellRoutes } from '../app.routes';
import { TitleStrategy } from '@angular/router';
import { SettingsTitleStrategy } from '../core/services/settings-title-strategy';
import { SystemSignalRService } from '../core/services/system-signalr.service';
import { SettingsService } from '../core/services/settings.service';
import { AccountService } from '../features/settings/accounts/account.service';
import { DispatchService } from '../core/services/dispatch.service';
import { CreditsService } from '../core/services/credits.service';
import { UsageService } from '../core/services/usage.service';
import { UsageSnapshot } from '../core/models/usage.model';
import { FakeHubTransport, provideFakeHubs } from '../core/testing/fake-hub-transport';
import { FakeConnectionGate, provideFakeConnectionGate } from '../core/testing/fake-connection-gate';
import { AgentActivity } from '../core/models/agent-activity.model';
import { FakeNotificationApi } from '../core/testing/fake-notification-api';
import { NOTIFICATION_API, NOTIFICATIONS_STORAGE_KEY } from '../core/services/browser-notifications.service';
import { IssueService } from '../features/issues/issue.service';

/** Stands in for a routed page whose own dependencies the shell spec does not provide. */
@Component({ template: '' })
class StubPageComponent {}

function createMockSettingsService(isColdBuildBlocking = false) {
  return {
    isColdBuildBlocking: signal(isColdBuildBlocking).asReadonly(),
    hasUsableImage: signal<boolean | null>(!isColdBuildBlocking).asReadonly(),
    imageBuildStatus: signal('Idle').asReadonly(),
    imageBuildLogTail: signal(null).asReadonly(),
    settings: signal(null).asReadonly(),
    authSettings: signal(null),
    loading: signal(false),
    saving: signal(false),
    switching: signal(false),
    saveSuccess: signal(false),
    workerLimits: signal(null).asReadonly(),
    savingLimits: signal(false).asReadonly(),
    saveLimitsSuccess: signal(false).asReadonly(),
    loadError: signal(null).asReadonly(),
    saveError: signal(null).asReadonly(),
    switchError: signal(null).asReadonly(),
    saveLimitsError: signal(null).asReadonly(),
    savingDispatch: signal(false).asReadonly(),
    saveDispatchSuccess: signal(false).asReadonly(),
    saveDispatchError: signal(null).asReadonly(),
    workerImageFlags: signal(null).asReadonly(),
    savingImageFlags: signal(false).asReadonly(),
    saveImageFlagsSuccess: signal(false).asReadonly(),
    saveImageFlagsError: signal(null).asReadonly(),
    loadSettings: () => {},
    retryImageBuild: () => {},
    updateAuthMode: () => {},
    updateWorkerLimits: () => {},
    updateDispatchSettings: () => {},
    scanOAuthCredentials: () => {},
    updateWorkerImageFlags: () => {},
  };
}

function createMockAccountService() {
  const srAnnouncementSignal: WritableSignal<string> = signal('');
  return {
    accounts: signal([{ id: '1' }]).asReadonly(),
    loading: signal(false).asReadonly(),
    saving: signal(false).asReadonly(),
    deletingAccountId: signal<string | null>(null).asReadonly(),
    validating: signal(false).asReadonly(),
    saveSuccess: signal(false).asReadonly(),
    validationResult: signal(null).asReadonly(),
    saveError: signal(null).asReadonly(),
    deleteFailure: signal(null).asReadonly(),
    loadError: signal(null).asReadonly(),
    validationError: signal(null).asReadonly(),
    srAnnouncement: srAnnouncementSignal.asReadonly(),
    _srAnnouncementSignal: srAnnouncementSignal,
    loadAccounts: () => {},
    createAccount: () => {},
    updateAccount: () => {},
    deleteAccount: () => {},
    validateToken: () => {},
  };
}

function createMockDispatchService() {
  return {
    isDispatchPaused: signal(false).asReadonly(),
    usageLimitResetsAt: signal(null).asReadonly(),
    resuming: signal(false).asReadonly(),
    pausedHosts: signal([]).asReadonly(),
    packageProxyPause: signal(null).asReadonly(),
    resumeDispatch: () => {},
    updateFromSettings: () => {},
  };
}

function createMockSignalRService() {
  return {
    notifications: signal([]).asReadonly(),
    reconnected: new Subject<void>(),
    creditsNotification: new Subject<void>(),
    applyDockerAvailability: () => {},
  };
}

function createMockCreditsService() {
  return {
    nextProbeAt: signal<string | null>(null).asReadonly(),
    isChecking: signal<boolean>(false).asReadonly(),
    checkNow: () => {},
    updateFromCredentials: () => {},
  };
}

function buildTestSnapshot(overrides: Partial<UsageSnapshot> = {}): UsageSnapshot {
  return {
    limits: [
      { kind: 'session', percent: 42, resetsAt: '2026-10-30T06:00:00Z', modelDisplayName: null, severity: 'normal', isActive: true },
      { kind: 'weekly_all', percent: 78, resetsAt: '2026-11-03T09:00:00Z', modelDisplayName: null, severity: 'warning', isActive: false },
    ],
    extraUsage: null,
    capturedAt: '2026-10-30T01:00:00Z',
    accountEmail: 'ops@acme.com',
    lastRefreshFailedAt: null,
    source: 'usageReport',
    ...overrides,
  };
}

function createMockUsageService(snapshot: UsageSnapshot | null = null) {
  return {
    snapshot: signal(snapshot).asReadonly(),
    refreshState: signal('idle').asReadonly(),
    refresh: vi.fn(),
  };
}

function buildAgentActivity(workerRunId: string, issueId: string): AgentActivity {
  return {
    workerRunId,
    issueId,
    role: 'implement',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: null,
    tasks: [],
    currentTask: null,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: 0 },
    backgroundTasks: [],
  };
}

function setupApp(
  isColdBuildBlocking = false,
  usageSnapshot: UsageSnapshot | null = buildTestSnapshot(),
  gate = new FakeConnectionGate(),
  appRoutes: Routes = shellRoutes,
) {
  const mockAccountService = createMockAccountService();
  const workerHub = new FakeHubTransport();
  workerHub.invokeResult = () => Promise.resolve({ workerActivities: [], agentActivities: [] });
  const suggestionsHub = new FakeHubTransport();
  TestBed.configureTestingModule({
    imports: [ShellComponent],
    providers: [
      provideRouter(appRoutes),
      { provide: TitleStrategy, useClass: SettingsTitleStrategy },
      provideHttpClient(),
      provideHttpClientTesting(),
      provideFakeHubs({ workers: workerHub, suggestions: suggestionsHub }),
      provideFakeConnectionGate(gate),
      { provide: SettingsService, useValue: createMockSettingsService(isColdBuildBlocking) },
      { provide: AccountService, useValue: mockAccountService },
      { provide: DispatchService, useValue: createMockDispatchService() },
      { provide: SystemSignalRService, useValue: createMockSignalRService() },
      { provide: CreditsService, useValue: createMockCreditsService() },
      { provide: UsageService, useValue: createMockUsageService(usageSnapshot) },
    ],
  });
  const fixture = TestBed.createComponent(ShellComponent);
  fixture.detectChanges();
  return { fixture, mockAccountService, workerHub, suggestionsHub };
}

/** Answers the pending-count request the shell's count service has in flight. */
function flushPendingCount(fixture: ComponentFixture<ShellComponent>, total: number | 'error'): void {
  const http = TestBed.inject(HttpTestingController);
  const req = http.expectOne((r) => r.url === '/api/suggestions' && r.params.get('state') === 'open');
  if (total === 'error') {
    req.flush(null, { status: 500, statusText: 'Server Error' });
  } else {
    req.flush({ items: [], nextCursor: null, total });
  }
  fixture.detectChanges();
}

/** A suggestion changed: the count service refetches, and the new count is answered. */
function pendingCountChangesTo(
  fixture: ComponentFixture<ShellComponent>,
  suggestionsHub: FakeHubTransport,
  total: number,
): void {
  suggestionsHub.emit('SuggestionUpdated', { id: 's-1', state: 'open' });
  flushPendingCount(fixture, total);
}

function suggestionsLink(fixture: ComponentFixture<ShellComponent>): HTMLAnchorElement {
  return (fixture.nativeElement as HTMLElement).querySelector<HTMLAnchorElement>('nav a[href="/suggestions"]')!;
}

function announcement(fixture: ComponentFixture<ShellComponent>): string {
  return (fixture.nativeElement as HTMLElement).querySelector('.app__sr-announcer')?.textContent?.trim() ?? '';
}

describe('ShellComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('should create the app', () => {
    const { fixture } = setupApp();
    const app = fixture.componentInstance;
    expect(app).toBeTruthy();
  });

  it('should render header with Foundry logo', async () => {
    const { fixture } = setupApp();
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('.app-header__logo')?.textContent).toContain('Foundry');
  });

  it('links the Foundry logo to the board', async () => {
    const { fixture } = setupApp();
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('a.app-header__logo')?.getAttribute('href')).toBe('/');
  });

  it('navigates between Board, History, Suggestions and Statistics from the main nav', async () => {
    // Arrange
    const { fixture } = setupApp();
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;

    // Act
    const nav = compiled.querySelector('nav[aria-label="Main"]');
    const links = [...(nav?.querySelectorAll('a') ?? [])];

    // Assert
    expect(links.map((a) => [a.textContent?.trim(), a.getAttribute('href')])).toEqual([
      ['Board', '/'],
      ['History', '/issues'],
      ['Suggestions', '/suggestions'],
      ['Statistics', '/statistics'],
    ]);
  });

  it('keeps the status cluster outside the main nav', async () => {
    // Arrange
    const { fixture } = setupApp();
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;

    // Act
    const status = compiled.querySelector('.app-header__status');

    // Assert
    expect(status?.tagName).toBe('DIV');
    expect(status?.closest('nav')).toBeNull();
    expect(status?.querySelector('fd-agents-chip')).not.toBeNull();
  });

  it('should include the forge overlay component', () => {
    const { fixture } = setupApp();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('fd-forge-overlay')).not.toBeNull();
  });

  // F1: header, system banner, and main are not inert when overlay is not blocking
  it('should not set inert on header, system-banner, or main when overlay is not blocking', () => {
    // Arrange
    const { fixture } = setupApp(false);

    // Act
    const compiled = fixture.nativeElement as HTMLElement;
    const header = compiled.querySelector('header');
    const banner = compiled.querySelector('fd-system-banner');
    const main = compiled.querySelector('main');

    // Assert
    expect(header?.hasAttribute('inert')).toBe(false);
    expect(banner?.hasAttribute('inert')).toBe(false);
    expect(main?.hasAttribute('inert')).toBe(false);
  });

  // Step 3: toast host is mounted exactly once at app root, outside inert regions
  it('should render exactly one fd-toast host', () => {
    // Arrange
    const { fixture } = setupApp();

    // Act
    const compiled = fixture.nativeElement as HTMLElement;
    const toastHosts = compiled.querySelectorAll('fd-toast');

    // Assert
    expect(toastHosts.length).toBe(1);
  });

  it('should render fd-toast outside inert-gated regions', () => {
    // Arrange
    const { fixture } = setupApp(true);

    // Act
    const compiled = fixture.nativeElement as HTMLElement;
    const toastHost = compiled.querySelector('fd-toast');
    const main = compiled.querySelector('main');
    const header = compiled.querySelector('header');
    const banner = compiled.querySelector('fd-system-banner');

    // Assert — fd-toast must not be a descendant of any inert element
    expect(toastHost).not.toBeNull();
    expect(main?.contains(toastHost)).toBe(false);
    expect(header?.contains(toastHost)).toBe(false);
    expect(banner?.contains(toastHost)).toBe(false);
  });

  // F1: header, system banner, and main are inert when overlay is blocking
  it('should set inert on header, system-banner, and main when overlay is blocking', () => {
    // Arrange
    const { fixture } = setupApp(true);

    // Act
    const compiled = fixture.nativeElement as HTMLElement;
    const header = compiled.querySelector('header');
    const banner = compiled.querySelector('fd-system-banner');
    const main = compiled.querySelector('main');

    // Assert
    expect(header?.hasAttribute('inert')).toBe(true);
    expect(banner?.hasAttribute('inert')).toBe(true);
    expect(main?.hasAttribute('inert')).toBe(true);
  });

  // Step 7: exactly one polite live region exists in the app shell
  it('should render exactly one aria-live="polite" region in the shell', () => {
    // Arrange
    const { fixture } = setupApp();

    // Act
    const compiled = fixture.nativeElement as HTMLElement;
    const liveRegions = compiled.querySelectorAll('[aria-live="polite"]');

    // Assert
    expect(liveRegions.length).toBe(1);
  });

  it('should render the sr-announcer region outside any inert subtree (sibling of main)', () => {
    // Arrange
    const { fixture } = setupApp(true);

    // Act
    const compiled = fixture.nativeElement as HTMLElement;
    const announcer = compiled.querySelector('.app__sr-announcer');
    const main = compiled.querySelector('main');
    const header = compiled.querySelector('header');
    const banner = compiled.querySelector('fd-system-banner');

    // Assert — announcer must not be a descendant of any inert element
    expect(announcer).not.toBeNull();
    expect(main?.contains(announcer)).toBe(false);
    expect(header?.contains(announcer)).toBe(false);
    expect(banner?.contains(announcer)).toBe(false);
  });

  it('should update the sr-announcer text when srAnnouncement signal changes', () => {
    // Arrange
    const { fixture, mockAccountService } = setupApp();
    const compiled = fixture.nativeElement as HTMLElement;

    // Assert initial state
    const announcer = compiled.querySelector('.app__sr-announcer');
    expect(announcer?.textContent?.trim()).toBe('');

    // Act — push a non-empty value through the writable signal
    mockAccountService._srAnnouncementSignal.set('Account added.');
    fixture.detectChanges();

    // Assert — binding reflects the updated signal value
    expect(announcer?.textContent?.trim()).toBe('Account added.');
  });

  it('should render sr-announcer with aria-atomic="true"', () => {
    // Arrange
    const { fixture } = setupApp();

    // Act
    const compiled = fixture.nativeElement as HTMLElement;
    const announcer = compiled.querySelector('.app__sr-announcer');

    // Assert
    expect(announcer?.getAttribute('aria-atomic')).toBe('true');
  });

  // Behavior f: nav order is widget → chip → settings link
  it('should render fd-usage-widget before fd-account-chip before .app-header__settings-link', () => {
    // Arrange — provide a non-null snapshot so the widget renders
    const { fixture } = setupApp(false, buildTestSnapshot());
    const compiled = fixture.nativeElement as HTMLElement;
    const nav = compiled.querySelector('.app-header__status');

    // Assert
    expect(nav).not.toBeNull();
    const widget = nav?.querySelector('fd-usage-widget');
    const chip = nav?.querySelector('fd-account-chip');
    const settingsLink = nav?.querySelector('.app-header__settings-link');
    expect(widget).not.toBeNull();
    expect(chip).not.toBeNull();
    expect(settingsLink).not.toBeNull();

    const navChildren = Array.from(nav?.children ?? []);
    const widgetIndex = navChildren.indexOf(widget as Element);
    const chipIndex = navChildren.indexOf(chip as Element);
    const settingsIndex = navChildren.indexOf(settingsLink as Element);
    // widget < chip < settings
    expect(widgetIndex).toBeLessThan(chipIndex);
    expect(chipIndex).toBeLessThan(settingsIndex);
  });

  // Behavior f: fd-usage-widget emits no DOM content when snapshot is null
  it('should not render the usage widget trigger when usage snapshot is null', () => {
    // Arrange — null snapshot means widget renders no trigger
    const { fixture } = setupApp(false, null);
    const compiled = fixture.nativeElement as HTMLElement;

    // Assert — no trigger button rendered
    expect(compiled.querySelector('.usage-widget__trigger')).toBeNull();
  });

  describe('active-agents chip', () => {
    it('should render the chip before the usage widget, linking to the Board', () => {
      // Arrange
      const { fixture } = setupApp();
      const compiled = fixture.nativeElement as HTMLElement;

      // Act
      const nav = compiled.querySelector('.app-header__status');
      const navChildren = Array.from(nav?.children ?? []);
      const agentsChip = nav?.querySelector('fd-agents-chip');
      const link = agentsChip?.querySelector('a');

      // Assert
      expect(link?.getAttribute('href')).toBe('/');
      expect(navChildren.indexOf(agentsChip as Element)).toBeLessThan(
        navChildren.indexOf(nav?.querySelector('fd-usage-widget') as Element));
    });

    it('should show the idle state when no agents are working', () => {
      // Arrange
      const { fixture } = setupApp();
      const compiled = fixture.nativeElement as HTMLElement;

      // Act
      const link = compiled.querySelector('.agents-chip');

      // Assert
      expect(link?.classList).toContain('agents-chip--idle');
      expect(link?.textContent).toContain('Agents idle');
      expect(link?.getAttribute('aria-label')).toBe('Agents idle. Open the Board');
    });

    it('should update the count live as agent activity arrives', () => {
      // Arrange
      const { fixture, workerHub } = setupApp();
      const compiled = fixture.nativeElement as HTMLElement;

      // Act
      workerHub.emit('AgentActivity', buildAgentActivity('run-1', 'issue-1'));
      workerHub.emit('AgentActivity', buildAgentActivity('run-2', 'issue-2'));
      fixture.detectChanges();

      // Assert
      const link = compiled.querySelector('.agents-chip');
      expect(link?.classList).not.toContain('agents-chip--idle');
      expect(link?.textContent).toContain('2 agents working');
    });

    it('should announce count changes through the shell announcer but not the initial count', () => {
      // Arrange
      const { fixture, workerHub } = setupApp();
      const compiled = fixture.nativeElement as HTMLElement;
      const announcer = compiled.querySelector('.app__sr-announcer');
      expect(announcer?.textContent?.trim()).toBe('');

      // Act
      workerHub.emit('AgentActivity', buildAgentActivity('run-1', 'issue-1'));
      fixture.detectChanges();

      // Assert
      expect(announcer?.textContent?.trim()).toBe('1 agent working');
    });

    it('should not announce count changes while the connection gate is up', () => {
      // Arrange
      const gate = new FakeConnectionGate();
      gate.phase.set('reloading');
      const { fixture, workerHub } = setupApp(false, buildTestSnapshot(), gate);

      // Act
      workerHub.emit('AgentActivity', buildAgentActivity('run-1', 'issue-1'));
      fixture.detectChanges();

      // Assert
      expect((fixture.nativeElement as HTMLElement).querySelector('.app__sr-announcer')?.textContent?.trim()).toBe('');
    });

    it('should not announce token-only updates for an already counted run', () => {
      // Arrange
      const { fixture, mockAccountService, workerHub } = setupApp();
      const compiled = fixture.nativeElement as HTMLElement;
      workerHub.emit('AgentActivity', buildAgentActivity('run-1', 'issue-1'));
      fixture.detectChanges();
      mockAccountService._srAnnouncementSignal.set('Account added.');
      fixture.detectChanges();

      // Act — a later payload for the same run changes nothing countable.
      workerHub.emit('AgentActivity', {
        ...buildAgentActivity('run-1', 'issue-1'),
        tokens: { inputTokens: 10, outputTokens: 20 },
      });
      fixture.detectChanges();

      // Assert
      expect(compiled.querySelector('.app__sr-announcer')?.textContent?.trim()).toBe('Account added.');
    });
  });

  describe('pending suggestions badge', () => {
    it('hides the badge and keeps the link named Suggestions when nothing is pending', () => {
      // Arrange
      const { fixture } = setupApp();

      // Act
      flushPendingCount(fixture, 0);

      // Assert
      const link = suggestionsLink(fixture);
      expect(link.querySelector('.app-header__nav-badge')).toBeNull();
      expect(link.getAttribute('aria-label')).toBeNull();
      expect(link.textContent?.trim()).toBe('Suggestions');
    });

    it('hides the badge when the count could not be fetched', () => {
      // Arrange
      const { fixture } = setupApp();

      // Act
      flushPendingCount(fixture, 'error');

      // Assert
      const link = suggestionsLink(fixture);
      expect(link.querySelector('.app-header__nav-badge')).toBeNull();
      expect(link.getAttribute('aria-label')).toBeNull();
    });

    it('shows the count after the link text, hidden from assistive technology, and names the link with it', () => {
      // Arrange
      const { fixture } = setupApp();

      // Act
      flushPendingCount(fixture, 3);

      // Assert
      const link = suggestionsLink(fixture);
      const badge = link.querySelector('.app-header__nav-badge');
      expect(badge?.textContent?.trim()).toBe('3');
      expect(badge?.getAttribute('aria-hidden')).toBe('true');
      expect(link.lastElementChild).toBe(badge);
      expect(link.getAttribute('aria-label')).toBe('Suggestions, 3 pending');
    });

    it('caps the badge at 99+ while the accessible name carries the full number', () => {
      // Arrange
      const { fixture } = setupApp();

      // Act
      flushPendingCount(fixture, 120);

      // Assert
      const link = suggestionsLink(fixture);
      expect(link.querySelector('.app-header__nav-badge')?.textContent?.trim()).toBe('99+');
      expect(link.getAttribute('aria-label')).toBe('Suggestions, 120 pending');
    });

    it('shows 99 uncapped', () => {
      // Arrange
      const { fixture } = setupApp();

      // Act
      flushPendingCount(fixture, 99);

      // Assert
      expect(suggestionsLink(fixture).querySelector('.app-header__nav-badge')?.textContent?.trim()).toBe('99');
    });
  });

  describe('pending suggestions announcement', () => {
    it('does not announce the initial count', () => {
      // Arrange
      const { fixture } = setupApp();

      // Act
      flushPendingCount(fixture, 2);

      // Assert
      expect(announcement(fixture)).toBe('');
    });

    it('announces a rise in the count', () => {
      // Arrange
      const { fixture, suggestionsHub } = setupApp();
      flushPendingCount(fixture, 0);

      // Act
      pendingCountChangesTo(fixture, suggestionsHub, 1);

      // Assert
      expect(announcement(fixture)).toBe('1 pending suggestion');
    });

    it('announces a rise to several with the plural', () => {
      // Arrange
      const { fixture, suggestionsHub } = setupApp();
      flushPendingCount(fixture, 1);

      // Act
      pendingCountChangesTo(fixture, suggestionsHub, 3);

      // Assert
      expect(announcement(fixture)).toBe('3 pending suggestions');
    });

    it('does not announce a fall in the count', () => {
      // Arrange
      const { fixture, suggestionsHub } = setupApp();
      flushPendingCount(fixture, 3);

      // Act
      pendingCountChangesTo(fixture, suggestionsHub, 2);

      // Assert
      expect(announcement(fixture)).toBe('');
    });

    it('does not announce the first count after a failed fetch', () => {
      // Arrange
      const { fixture, suggestionsHub } = setupApp();
      flushPendingCount(fixture, 'error');

      // Act
      pendingCountChangesTo(fixture, suggestionsHub, 4);

      // Assert
      expect(announcement(fixture)).toBe('');
    });

    it('does not announce a rise while the Suggestions page is open', async () => {
      // Arrange
      const { fixture, suggestionsHub } = setupApp(false, buildTestSnapshot(), new FakeConnectionGate(), [
        { path: 'suggestions', component: StubPageComponent },
      ]);
      flushPendingCount(fixture, 1);
      await TestBed.inject(Router).navigateByUrl('/suggestions?target=foundry');
      fixture.detectChanges();

      // Act
      pendingCountChangesTo(fixture, suggestionsHub, 2);

      // Assert
      expect(announcement(fixture)).toBe('');
    });
  });

  describe('tab title count', () => {
    function issueRequests(): ReturnType<HttpTestingController['match']> {
      return TestBed.inject(HttpTestingController).match((r) => r.url === '/api/issues');
    }

    async function setupOn(url: string, routes: Routes) {
      const result = setupApp(false, buildTestSnapshot(), new FakeConnectionGate(), routes);
      await TestBed.inject(Router).navigateByUrl(url);
      result.fixture.detectChanges();
      return result;
    }

    const pages: Routes = [
      { path: 'statistics', component: StubPageComponent, title: 'Statistics' },
      { path: 'issues', component: StubPageComponent, title: 'History' },
      { path: 'issues/:id', component: StubPageComponent, title: 'Issue' },
      { path: '', pathMatch: 'full', component: StubPageComponent, title: 'Board' },
    ];

    it('loads the issue list once when the first page is not one that loads it', async () => {
      // Act
      await setupOn('/statistics', pages);

      // Assert
      const requests = issueRequests();
      expect(requests).toHaveLength(1);
      requests[0].flush({ items: [], nextCursor: null });
    });

    it.each(['/', '/issues/abc'])('does not load the issue list itself on %s', async (url) => {
      // Act
      await setupOn(url, pages);

      // Assert
      expect(issueRequests()).toHaveLength(0);
    });

    it('does not load the list again on a later navigation', async () => {
      // Arrange
      await setupOn('/statistics', pages);
      issueRequests()[0].flush({ items: [], nextCursor: null });

      // Act
      await TestBed.inject(Router).navigateByUrl('/issues');

      // Assert
      expect(issueRequests()).toHaveLength(0);
    });

    it('prefixes the title with the Needs you count once the list arrives, and drops it when the shell is destroyed', async () => {
      // Arrange
      const { fixture } = await setupOn('/statistics', pages);
      const requests = issueRequests();
      expect(document.title).toBe('Statistics — Foundry');

      // Act
      requests[0].flush({
        items: [
          { id: 'a', issueNumber: 1, title: 't', state: 'review', needsAction: true },
          { id: 'b', issueNumber: 2, title: 't', state: 'review', needsAction: true },
        ],
        nextCursor: null,
      });
      fixture.detectChanges();
      await fixture.whenStable();

      // Assert
      expect(document.title).toBe('(2) Statistics — Foundry');
      fixture.destroy();
      expect(document.title).toBe('Statistics — Foundry');
    });

    it('starts the browser notifier, so an issue that starts needing action after the first load notifies', async () => {
      // Arrange
      const api = new FakeNotificationApi();
      api.permission = 'granted';
      localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on');
      Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'hidden' });
      TestBed.overrideProvider(NOTIFICATION_API, { useValue: api });
      const { fixture } = await setupOn('/statistics', pages);
      issueRequests()[0].flush({ items: [], nextCursor: null });
      fixture.detectChanges();
      await fixture.whenStable();

      // Act
      const reload = TestBed.inject(IssueService).loadIssues();
      issueRequests()[0].flush({
        items: [{ id: 'a', issueNumber: 7, title: 'Add retry', state: 'awaiting_input', needsAction: true, enteredStateAt: '2026-12-01T00:00:00Z' }],
        nextCursor: null,
      });
      await reload;
      vi.useFakeTimers();
      fixture.detectChanges();
      vi.advanceTimersByTime(2000);
      vi.useRealTimers();

      // Assert
      expect(api.shown.map((n) => n.title)).toEqual(['#7 needs you: Needs answers']);
      localStorage.clear();
      delete (document as { visibilityState?: unknown }).visibilityState;
    });

    it('shows no prefix when the list failed to load', async () => {
      // Arrange
      const { fixture } = await setupOn('/statistics', pages);
      vi.spyOn(console, 'error').mockImplementation(() => undefined);

      // Act
      issueRequests()[0].flush(null, { status: 500, statusText: 'Server Error' });
      fixture.detectChanges();
      await fixture.whenStable();

      // Assert
      expect(document.title).toBe('Statistics — Foundry');
    });
  });
});
