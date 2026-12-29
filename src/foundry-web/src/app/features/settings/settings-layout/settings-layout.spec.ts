import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router, TitleStrategy } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { NEVER } from 'rxjs';
import { SettingsLayoutComponent } from './settings-layout';
import { SettingsService } from '../../../core/services/settings.service';
import { SystemSignalRService } from '../../../core/services/system-signalr.service';
import { RateBudgetService } from '../../../core/services/rate-budget.service';
import { SETTINGS_ROUTES } from '../settings.routes';
import { SettingsTitleStrategy } from '../../../core/services/settings-title-strategy';

const CONTENT_SELECTOR = '.settings-layout__content';

/** Minimal component with no heading — used to test the content-element focus fallback. */
@Component({
  selector: 'fd-no-heading-fallback',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '<p>No heading here</p>',
})
class NoHeadingFallbackComponent {}

/** Minimal component whose primary heading is an h1 — proves the selector targets h1, not only h2. */
@Component({
  selector: 'fd-h1-detail-stub',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '<h1>Detail page</h1>',
})
class H1DetailStubComponent {}

const mockSystemSignalR = { reconnected: NEVER, reloadTrigger: NEVER, loginSessionUpdate: NEVER, notifications: signal([]).asReadonly() };
const mockRateBudgetService = { snapshot: signal(null).asReadonly() };

const SETTINGS_RESPONSE = {
  maxConcurrent: 3,
  timeoutMinutes: 60,
  probeIntervalMinutes: 60,
  usageLimitResetsAt: null,
  isDispatchPaused: false,
  autoResumeOnUsageReset: true,
  imageTag: 'foundry-worker:local',
  buildEnabled: true,
  nestedDockerEnabled: false,
  imageBuildStatus: 'Idle',
  lastImageBuildError: null,
  hasUsableImage: false,
};

const CREDENTIALS_RESPONSE = {
  accountId: '00000000-0000-0000-0000-000000000001',
  authMode: 'ApiKey',
  oAuthStatus: 'NotConfigured',
  subscriptionType: null,
  oAuthAccountEmail: null,
  oAuthAccountOrgName: null,
};

function setup() {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [SettingsLayoutComponent],
    providers: [
      SettingsService,
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: SystemSignalRService, useValue: mockSystemSignalR },
    ],
  });

  const fixture = TestBed.createComponent(SettingsLayoutComponent);
  const httpMock = TestBed.inject(HttpTestingController);
  return { fixture, httpMock };
}

function flushSettings(httpMock: HttpTestingController, response: object = SETTINGS_RESPONSE): void {
  httpMock.expectOne('/api/settings').flush(response);
  httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
}

function flushSettingsError(httpMock: HttpTestingController): void {
  // forkJoin cancels /api/credentials once /api/settings errors
  httpMock.expectOne('/api/settings').flush('Server Error', {
    status: 500,
    statusText: 'Internal Server Error',
  });
  httpMock.match('/api/credentials'); // consume the cancelled request
}

describe('SettingsLayoutComponent', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
  });

  it('should render the "Settings" heading', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    flushSettings(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const heading = el.querySelector('.settings-layout__heading');
    expect(heading?.textContent?.trim()).toBe('Settings');
  });

  it('should render sidebar nav with all its links in order', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    flushSettings(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const navLinks = el.querySelectorAll('.settings-layout__nav-link');
    const linkTexts = Array.from(navLinks).map(link => link.textContent?.trim());
    expect(linkTexts).toEqual([
      'Dispatch',
      'Notifications',
      'Worker image',
      'Worker environment',
      'Claude Code',
      'Worker roles',
      'Self-improvement',
      'Provider hosts',
      'Accounts',
      'Package sources',
      'Repositories',
    ]);
  });

  it('should render a decorative nav divider between Provider hosts and Accounts', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    flushSettings(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const divider = el.querySelector('.settings-layout__nav-divider') as HTMLElement;
    expect(divider).toBeTruthy();
    expect(divider.getAttribute('aria-hidden')).toBe('true');
    expect(divider.tagName.toLowerCase()).toBe('hr');
  });

  it('should wrap nav links in a nav element with aria-label', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    flushSettings(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const nav = el.querySelector('nav.settings-layout__sidebar');
    expect(nav).toBeTruthy();
    expect(nav?.getAttribute('aria-label')).toBe('Settings navigation');
  });

  it('should call loadSettings on initialization', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();

    // Assert
    const req = httpMock.expectOne('/api/settings');
    expect(req.request.method).toBe('GET');
    req.flush(SETTINGS_RESPONSE);
    httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
  });

  it('should show a loading indicator while settings are loading', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const loadingEl = el.querySelector('fd-skeleton [role="status"]');
    expect(loadingEl).toBeTruthy();
    expect(loadingEl?.getAttribute('role')).toBe('status');

    flushSettings(httpMock);
  });

  it('should hide loading indicator after settings load', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushSettings(httpMock);

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const loadingEl = el.querySelector('fd-skeleton');
    expect(loadingEl).toBeFalsy();
  });

  it('should show error state when loadSettings fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock } = setup();
    fixture.detectChanges();

    // Act
    flushSettingsError(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const errorEl = el.querySelector('fd-load-error [role="alert"]');
    expect(errorEl).toBeTruthy();
    expect(errorEl?.getAttribute('role')).toBe('alert');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings' }));
  });

  it('should render a retry button in the error state', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushSettingsError(httpMock);
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const retryBtn = el.querySelector('.load-error__retry') as HTMLButtonElement;

    // Assert
    expect(retryBtn).toBeTruthy();
    expect(retryBtn.textContent?.trim()).toBe('Retry');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings' }));
  });

  it('should call loadSettings when retry button is clicked', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushSettingsError(httpMock);
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const retryBtn = el.querySelector('.load-error__retry') as HTMLButtonElement;
    retryBtn.click();

    // Assert — retry triggers both endpoints again
    flushSettings(httpMock);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings' }));
  });

  it('should not render sidebar or router-outlet while loading', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.settings-layout__sidebar')).toBeFalsy();
    expect(el.querySelector('router-outlet')).toBeFalsy();

    flushSettings(httpMock);
  });

  it('should not render sidebar or router-outlet when in error state', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock } = setup();
    fixture.detectChanges();

    // Act
    flushSettingsError(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.settings-layout__sidebar')).toBeFalsy();
    expect(el.querySelector('router-outlet')).toBeFalsy();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings' }));
  });

  it('should render sidebar and router-outlet after settings load', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushSettings(httpMock);

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.settings-layout__sidebar')).toBeTruthy();
    expect(el.querySelector('router-outlet')).toBeTruthy();
  });

  it('should leave the header without links, since the navbar links History', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    flushSettings(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const header = el.querySelector('.settings-layout__header');
    expect(header).toBeTruthy();
    expect(header?.querySelector('a')).toBeNull();
  });

  it('should redirect from /settings to /settings/dispatch', async () => {
    // Arrange
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'settings', children: SETTINGS_ROUTES },
        ]),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
        { provide: RateBudgetService, useValue: mockRateBudgetService },
      ],
    });
    const router = TestBed.inject(Router);

    // Act
    await router.navigateByUrl('/settings');

    // Assert
    expect(router.url).toBe('/settings/dispatch');

    const hm = TestBed.inject(HttpTestingController);
    hm.match('/api/settings');
    hm.match('/api/credentials');
  });

  it('should redirect from /settings/general to /settings/dispatch', async () => {
    // Arrange
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'settings', children: SETTINGS_ROUTES },
        ]),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
        { provide: RateBudgetService, useValue: mockRateBudgetService },
      ],
    });
    const router = TestBed.inject(Router);

    // Act
    await router.navigateByUrl('/settings/general');

    // Assert
    expect(router.url).toBe('/settings/dispatch');

    const hm = TestBed.inject(HttpTestingController);
    hm.match('/api/settings');
    hm.match('/api/credentials');
  });

  it('should redirect the retired /settings/prompts page to /settings/roles', async () => {
    // Arrange
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'settings', children: SETTINGS_ROUTES },
        ]),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
        { provide: RateBudgetService, useValue: mockRateBudgetService },
      ],
    });
    const router = TestBed.inject(Router);

    // Act
    await router.navigateByUrl('/settings/prompts');

    // Assert
    expect(router.url).toBe('/settings/roles');

    const hm = TestBed.inject(HttpTestingController);
    hm.match('/api/settings');
    hm.match('/api/credentials');
    hm.match('/api/worker-roles');
  });

  it('should open a role details page at /settings/roles/:roleName and keep "Worker roles" active', async () => {
    // Arrange
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'settings', children: SETTINGS_ROUTES },
        ]),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
        { provide: RateBudgetService, useValue: mockRateBudgetService },
      ],
    });
    const httpMock = TestBed.inject(HttpTestingController);

    // Act
    const harness = await RouterTestingHarness.create('/settings/roles/implement');
    httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
    httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    // Assert
    const rootEl = harness.fixture.nativeElement as HTMLElement;
    expect(rootEl.querySelector('fd-role-detail')).not.toBeNull();
    const activeLink = rootEl.querySelector('.settings-layout__nav-link--active');
    expect(activeLink?.textContent?.trim()).toBe('Worker roles');
    expect(activeLink?.getAttribute('aria-current')).toBe('page');
    httpMock.match('/api/worker-roles');
    httpMock.match((req) => req.url === '/api/worker-roles/models');
  });

  it('should link the "Worker roles" nav item to the roles page', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    flushSettings(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const link = Array.from(el.querySelectorAll<HTMLAnchorElement>('.settings-layout__nav-link')).find(
      (a) => a.textContent?.trim() === 'Worker roles',
    );
    expect(link?.getAttribute('href')).toBe('/roles');
  });

  it('should set aria-current="page" on the active nav link when on dispatch', async () => {
    // Arrange
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'settings', children: SETTINGS_ROUTES },
        ]),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
        { provide: RateBudgetService, useValue: mockRateBudgetService },
      ],
    });
    const httpMock = TestBed.inject(HttpTestingController);
    const harness = await RouterTestingHarness.create('/settings/dispatch');
    httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
    httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    // Act
    const rootEl = harness.fixture.nativeElement as HTMLElement;

    // Assert
    const activeLink = rootEl.querySelector('.settings-layout__nav-link--active');
    expect(activeLink).toBeTruthy();
    expect(activeLink?.textContent?.trim()).toBe('Dispatch');
    expect(activeLink?.getAttribute('aria-current')).toBe('page');

    httpMock.verify();
  });

  it('should set document title to "Dispatch — Foundry Settings" when navigating to /settings/dispatch', async () => {
    // Arrange
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'settings', children: SETTINGS_ROUTES },
        ]),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
        { provide: RateBudgetService, useValue: mockRateBudgetService },
        { provide: TitleStrategy, useClass: SettingsTitleStrategy },
      ],
    });
    const httpMock = TestBed.inject(HttpTestingController);
    const harness = await RouterTestingHarness.create('/settings/dispatch');
    httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
    httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    // Act
    // (title set by router after navigation completes)

    // Assert
    expect(document.title).toContain('Dispatch');
    expect(document.title.endsWith(' — Foundry Settings')).toBe(true);

    httpMock.verify();
  });

  it('opens the Notifications page at /settings/notifications under its own title', async () => {
    // Arrange
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([{ path: 'settings', children: SETTINGS_ROUTES }]),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
        { provide: TitleStrategy, useClass: SettingsTitleStrategy },
      ],
    });
    const httpMock = TestBed.inject(HttpTestingController);

    // Act
    const harness = await RouterTestingHarness.create('/settings/notifications');
    httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
    httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
    harness.detectChanges();
    await harness.fixture.whenStable();
    harness.detectChanges();

    // Assert
    const root = harness.routeNativeElement as HTMLElement;
    expect(root.querySelector('fd-settings-notifications')).not.toBeNull();
    expect(root.querySelector('.settings-layout__nav-link--active')?.textContent?.trim()).toBe('Notifications');
    expect(document.title).toBe('Notifications — Foundry Settings');
  });

  describe('route-change focus management (WCAG 2.4.3, 2.4.1)', () => {
    function setupFocusHarness() {
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        providers: [
          SettingsService,
          provideHttpClient(),
          provideHttpClientTesting(),
          provideRouter([
            { path: 'settings', children: SETTINGS_ROUTES },
          ]),
          { provide: SystemSignalRService, useValue: mockSystemSignalR },
          { provide: RateBudgetService, useValue: mockRateBudgetService },
        ],
      });
      return TestBed.inject(HttpTestingController);
    }

    it('should move focus to the first heading in content on settings navigation', async () => {
      // Arrange
      const httpMock = setupFocusHarness();
      const harness = await RouterTestingHarness.create('/settings/dispatch');
      httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
      httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();

      // Act — navigate to a second page
      await harness.navigateByUrl('/settings/worker-image');
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();
      httpMock.expectOne('/api/workers/image-toolchain').flush({ status: 'unknown', imageId: null });

      // Assert — active element is a heading inside .settings-layout__content
      const rootEl = harness.fixture.nativeElement as HTMLElement;
      const contentEl = rootEl.querySelector(CONTENT_SELECTOR);
      const heading = contentEl?.querySelector('h1, h2') as HTMLElement | null;
      expect(heading).toBeTruthy();
      expect(document.activeElement).toBe(heading);

      httpMock.verify();
    });

    it('should not steal focus on initial load (first NavigationEnd)', async () => {
      // Arrange
      const httpMock = setupFocusHarness();
      const harness = await RouterTestingHarness.create('/settings/dispatch');
      httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
      httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();

      // Assert — focus was not moved to a heading in .settings-layout__content
      const rootEl = harness.fixture.nativeElement as HTMLElement;
      const contentEl = rootEl.querySelector(CONTENT_SELECTOR);
      const heading = contentEl?.querySelector('h1, h2') as HTMLElement | null;
      expect(document.activeElement).not.toBe(heading);

      httpMock.verify();
    });

    it('should programmatically set tabindex="-1" on a heading that lacks it (e.g. worker-environment)', async () => {
      // Arrange
      const httpMock = setupFocusHarness();
      const harness = await RouterTestingHarness.create('/settings/dispatch');
      httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
      httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();

      // Act — navigate to worker-environment whose <h2> has no tabindex
      await harness.navigateByUrl('/settings/worker-environment');
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();

      // Assert — tabindex="-1" was set and focus was moved
      const rootEl = harness.fixture.nativeElement as HTMLElement;
      const contentEl = rootEl.querySelector(CONTENT_SELECTOR);
      const heading = contentEl?.querySelector('h1, h2') as HTMLElement | null;
      expect(heading).toBeTruthy();
      expect(heading?.getAttribute('tabindex')).toBe('-1');
      expect(document.activeElement).toBe(heading);

      httpMock.verify();
    });

    it('should focus the content element and give it tabindex="-1" when no heading is rendered', async () => {
      // Arrange — use a minimal route with no heading after initial navigation
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        providers: [
          SettingsService,
          provideHttpClient(),
          provideHttpClientTesting(),
          provideRouter([
            {
              path: 'settings',
              children: [
                {
                  path: '',
                  loadComponent: () =>
                    import('./settings-layout').then((m) => m.SettingsLayoutComponent),
                  children: [
                    { path: 'dispatch', component: NoHeadingFallbackComponent },
                    { path: 'no-heading', component: NoHeadingFallbackComponent },
                  ],
                },
              ],
            },
          ]),
          { provide: SystemSignalRService, useValue: mockSystemSignalR },
          { provide: RateBudgetService, useValue: mockRateBudgetService },
        ],
      });
      const httpMock = TestBed.inject(HttpTestingController);
      const harness = await RouterTestingHarness.create('/settings/dispatch');
      httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
      httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();

      // Act — navigate to the page with no heading (triggers second NavigationEnd)
      await harness.navigateByUrl('/settings/no-heading');
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();

      // Assert — content element itself receives focus
      const rootEl = harness.fixture.nativeElement as HTMLElement;
      const contentEl = rootEl.querySelector(CONTENT_SELECTOR) as HTMLElement | null;
      expect(contentEl).toBeTruthy();
      expect(contentEl?.getAttribute('tabindex')).toBe('-1');
      expect(document.activeElement).toBe(contentEl);

      httpMock.verify();
    });

    it('should focus an <h1> when the route renders one (HEADING_SELECTOR covers h1, not only h2)', async () => {
      // Arrange — wire a stub route whose primary heading is an h1
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        providers: [
          SettingsService,
          provideHttpClient(),
          provideHttpClientTesting(),
          provideRouter([
            {
              path: 'settings',
              children: [
                {
                  path: '',
                  loadComponent: () =>
                    import('./settings-layout').then((m) => m.SettingsLayoutComponent),
                  children: [
                    { path: 'dispatch', component: NoHeadingFallbackComponent },
                    { path: 'detail', component: H1DetailStubComponent },
                  ],
                },
              ],
            },
          ]),
          { provide: SystemSignalRService, useValue: mockSystemSignalR },
          { provide: RateBudgetService, useValue: mockRateBudgetService },
        ],
      });
      const httpMock = TestBed.inject(HttpTestingController);
      const harness = await RouterTestingHarness.create('/settings/dispatch');
      httpMock.expectOne('/api/settings').flush(SETTINGS_RESPONSE);
      httpMock.expectOne('/api/credentials').flush(CREDENTIALS_RESPONSE);
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();

      // Act — navigate to the page with an h1 (second NavigationEnd triggers focus move)
      await harness.navigateByUrl('/settings/detail');
      harness.detectChanges();
      await harness.fixture.whenStable();
      harness.detectChanges();

      // Assert — the h1 receives focus
      const rootEl = harness.fixture.nativeElement as HTMLElement;
      const contentEl = rootEl.querySelector(CONTENT_SELECTOR);
      const heading = contentEl?.querySelector('h1, h2') as HTMLElement | null;
      expect(heading).toBeTruthy();
      expect(document.activeElement).toBe(heading);
      expect(document.activeElement?.tagName).toBe('H1');

      httpMock.verify();
    });
  });
});
