import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { NEVER } from 'rxjs';
import { SettingsService } from './core/services/settings.service';
import { AccountService } from './features/settings/accounts/account.service';
import { SystemSignalRService } from './core/services/system-signalr.service';
import { loadOperatorData } from './app.config';
import { FakeBrowserLocation, provideFakeBrowserLocation } from './core/testing/fake-browser-location';

const mockSystemSignalR = { reconnected: NEVER, reloadTrigger: NEVER, loginSessionUpdate: NEVER, notifications: signal([]).asReadonly() };

function buildSettingsResponse(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    maxConcurrent: 3,
    timeoutMinutes: 60,
    probeIntervalMinutes: 60,
    usageLimitResetsAt: null,
    isDispatchPaused: false,
    autoResumeOnUsageReset: true,
    nestedDockerEnabled: false,
    imageBuildStatus: 'Idle',
    lastImageBuildError: null,
    hasUsableImage: false,
    ...overrides,
  };
}

function buildCredentialsResponse(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    accountId: '00000000-0000-0000-0000-000000000001',
    authMode: 'ApiKey',
    oAuthStatus: 'NotConfigured',
    subscriptionType: null,
    oAuthAccountEmail: null,
    oAuthAccountOrgName: null,
    ...overrides,
  };
}

describe('app initializer', () => {
  afterEach(() => TestBed.resetTestingModule());

  // Cycle 1: initializer resolves even when both API calls error
  it('should resolve even when loadSettings and loadAccounts both error', async () => {
    // Arrange
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
      ],
    });

    const httpMock = TestBed.inject(HttpTestingController);
    const settingsService = TestBed.inject(SettingsService);
    const accountService = TestBed.inject(AccountService);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    const p = Promise.all([
      settingsService.loadSettings(),
      accountService.loadAccounts(),
    ]);

    // forkJoin cancels /api/credentials once /api/settings errors
    httpMock.expectOne('/api/settings').flush('error', { status: 500, statusText: 'Internal Server Error' });
    httpMock.match('/api/credentials'); // consume the cancelled request so httpMock.verify() passes
    httpMock.expectOne('/api/accounts').flush('error', { status: 500, statusText: 'Internal Server Error' });

    // Assert — promise resolves without throwing even when the API errors
    await p;
    expect(settingsService.loadError()).not.toBeNull();
    expect(accountService.loadError()).not.toBeNull();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings' }));
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/accounts' }));
  });

  // Cycle 2: initializer resolves successfully when both API calls succeed
  it('should resolve and populate signals when loadSettings and loadAccounts both succeed', async () => {
    // Arrange
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
      ],
    });

    const httpMock = TestBed.inject(HttpTestingController);
    const settingsService = TestBed.inject(SettingsService);
    const accountService = TestBed.inject(AccountService);

    // Act
    const p = Promise.all([
      settingsService.loadSettings(),
      accountService.loadAccounts(),
    ]);

    httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ hasUsableImage: true }));
    httpMock.expectOne('/api/credentials').flush(buildCredentialsResponse());
    httpMock.expectOne('/api/accounts').flush([{ id: '1', name: 'Test', providerType: 'github', baseUrl: 'https://api.github.com/', hasToken: true }]);

    // Assert — promise resolves and signals are populated
    await p;
    expect(settingsService.hasUsableImage()).toBe(true);
    expect(accountService.accounts().length).toBe(1);
  });
});

describe('loadOperatorData', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('loads nothing on the sign-in page, which has no session yet', async () => {
    // Arrange
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideFakeBrowserLocation(new FakeBrowserLocation('/sign-in', '?returnUrl=%2F')),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
      ],
    });
    const httpMock = TestBed.inject(HttpTestingController);

    // Act
    await TestBed.runInInjectionContext(() => loadOperatorData());

    // Assert
    httpMock.expectNone(() => true);
  });

  it('loads settings and accounts on a dashboard page', () => {
    // Arrange
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideFakeBrowserLocation(new FakeBrowserLocation('/board')),
        { provide: SystemSignalRService, useValue: mockSystemSignalR },
      ],
    });
    const httpMock = TestBed.inject(HttpTestingController);

    // Act
    void TestBed.runInInjectionContext(() => loadOperatorData());

    // Assert
    httpMock.expectOne('/api/settings');
    httpMock.expectOne('/api/accounts');
  });
});
