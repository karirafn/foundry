import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Signal, WritableSignal, signal } from '@angular/core';
import { Subject } from 'rxjs';
import { vi } from 'vitest';
import { SUBMIT_CODE_ERROR, SettingsService } from './settings.service';
import { LoginSessionUpdate } from '../models/settings.model';
import { DispatchService } from './dispatch.service';
import { SystemSignalRService } from './system-signalr.service';
import { SystemNotification } from '../models/system-notification.model';
import { AccountPresenceService } from './account-presence.service';

function createMockSignalRService() {
  const notificationsSignal: WritableSignal<SystemNotification[]> = signal([]);
  return {
    reconnected: new Subject<void>(),
    reloadTrigger: new Subject<void>(),
    loginSessionUpdate: new Subject<LoginSessionUpdate>(),
    notifications: notificationsSignal.asReadonly() as Signal<SystemNotification[]>,
    _notificationsSignal: notificationsSignal,
  };
}

function setupService(signalROverride?: ReturnType<typeof createMockSignalRService>) {
  const mockSignalR = signalROverride ?? createMockSignalRService();

  TestBed.configureTestingModule({
    providers: [
      SettingsService,
      DispatchService,
      { provide: SystemSignalRService, useValue: mockSignalR },
      provideHttpClient(),
      provideHttpClientTesting(),
    ],
  });
  return {
    service: TestBed.inject(SettingsService),
    dispatchService: TestBed.inject(DispatchService),
    httpMock: TestBed.inject(HttpTestingController),
    mockSignalR,
  };
}

function buildSettingsResponse(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    maxConcurrent: 3,
    timeoutMinutes: 60,
    probeIntervalMinutes: 60,
    pollIntervalSeconds: 30,
    usageLimitResetsAt: null,
    isDispatchPaused: false,
    autoResumeOnUsageReset: true,
    imageTag: 'foundry-worker:local',
    buildEnabled: true,
    nestedDockerEnabled: false,
    imageBuildStatus: 'Idle',
    lastImageBuildError: null,
    hasUsableImage: false,
    nextRetryAt: null,
    attempt: 0,
    allowedProviderHosts: [],
    ...overrides,
  };
}

function buildCredentialsResponse(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    accountId: '00000000-0000-0000-0000-000000000001',
    authMode: 'ApiKey',
    oAuthStatus: 'NotConfigured',
    apiKeyStatus: 'NotConfigured',
    subscriptionType: null,
    oAuthAccountEmail: null,
    oAuthAccountOrgName: null,
    nextProbeAt: null,
    ...overrides,
  };
}

function flushLoadSettings(httpMock: HttpTestingController, settingsOverrides: Record<string, unknown> = {}, credentialsOverrides: Record<string, unknown> = {}): void {
  httpMock.expectOne('/api/settings').flush(buildSettingsResponse(settingsOverrides));
  httpMock.expectOne('/api/credentials').flush(buildCredentialsResponse(credentialsOverrides));
}

describe('SettingsService', () => {
  let service: SettingsService;
  let dispatchService: DispatchService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    const setup = setupService();
    service = setup.service;
    dispatchService = setup.dispatchService;
    httpMock = setup.httpMock;
  });

  afterEach(() => httpMock.verify());

  // Cycle 1: initial signal state
  it('should start with null authSettings and loading false', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    // (no action — testing initial state)

    // Assert
    expect(service.authSettings()).toBeNull();
    expect(service.loading()).toBe(false);
    expect(service.loadError()).toBeNull();
  });

  it('should report the settings load as loaded, or failed when a request fails', async () => {
    // Arrange
    vi.spyOn(console, 'error').mockImplementation(() => {});

    // Act
    const loaded = service.loadSettings();
    flushLoadSettings(httpMock);
    const failed = service.loadSettings();
    httpMock.expectOne('/api/settings').flush('boom', { status: 500, statusText: 'Server Error' });
    httpMock.match('/api/credentials');

    // Assert
    expect(await loaded).toBe('loaded');
    expect(await failed).toBe('failed');
  });

  // Cycle 2: loadSettings populates authSettings signal
  it('should populate authSettings after loadSettings succeeds', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, {}, { authMode: 'ApiKey', oAuthStatus: 'NotConfigured', apiKeyStatus: 'NotConfigured' });

    // Assert
    const settings = service.authSettings();
    expect(settings).not.toBeNull();
    expect(settings!.mode).toBe('api_key');
    expect(settings!.apiKeyStatus).toBe('NotConfigured');
  });

  // Cycle 2a: apiKeyStatus NotConfigured maps through and derives apiKeyConfigured=false
  it('should map apiKeyStatus NotConfigured and derive apiKeyConfigured false', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, {}, { authMode: 'ApiKey', apiKeyStatus: 'NotConfigured' });

    // Assert
    const settings = service.authSettings();
    expect(settings!.apiKeyStatus).toBe('NotConfigured');
    expect(settings!.apiKeyConfigured).toBe(false);
  });

  // Cycle 2b: apiKeyStatus Present maps through and derives apiKeyConfigured=true
  it('should map apiKeyStatus Present and derive apiKeyConfigured true', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, {}, { authMode: 'ApiKey', apiKeyStatus: 'Present' });

    // Assert
    const settings = service.authSettings();
    expect(settings!.apiKeyStatus).toBe('Present');
    expect(settings!.apiKeyConfigured).toBe(true);
  });

  // Cycle 2c: apiKeyStatus Unreadable maps through and derives apiKeyConfigured=false
  it('should map apiKeyStatus Unreadable and derive apiKeyConfigured false', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, {}, { authMode: 'ApiKey', apiKeyStatus: 'Unreadable' });

    // Assert
    const settings = service.authSettings();
    expect(settings!.apiKeyStatus).toBe('Unreadable');
    expect(settings!.apiKeyConfigured).toBe(false);
  });

  // Cycle 3: loadSettings sets loading true during request
  it('should set loading to true while loadSettings is in flight', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();

    // Assert — before flush
    expect(service.loading()).toBe(true);
    flushLoadSettings(httpMock);
  });

  it('should set loading to false after loadSettings succeeds', () => {
    // Arrange
    service.loadSettings();
    flushLoadSettings(httpMock);

    // Assert
    expect(service.loading()).toBe(false);
  });

  // Cycle 4: loadSettings sets loadError on failure
  it('should set loadError when loadSettings fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.loadSettings();
    // forkJoin cancels the /api/credentials request once /api/settings errors
    httpMock.expectOne('/api/settings').flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });
    httpMock.match('/api/credentials'); // consume the cancelled request so httpMock.verify() passes

    // Assert
    expect(service.loadError()).not.toBeNull();
    expect(service.loading()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings' }));
  });

  it('should set loadError to a fixed user-facing string when loadSettings fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.loadSettings();
    // forkJoin cancels the /api/credentials request once /api/settings errors
    httpMock.expectOne('/api/settings').flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });
    httpMock.match('/api/credentials'); // consume the cancelled request so httpMock.verify() passes

    // Assert
    expect(service.loadError()).toBe('Failed to load settings');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings' }));
  });

  // Cycle 5: loadSettings maps OAuth mode — maps oAuthStatus straight through
  it('should map OAuth authMode to oauth mode string with oAuthStatus passed through', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, {}, {
      authMode: 'OAuth',
      oAuthStatus: 'Present',
      subscriptionType: 'pro',
    });

    // Assert
    const settings = service.authSettings();
    expect(settings!.mode).toBe('oauth');
    expect(settings!.oauth).not.toBeNull();
    expect(settings!.oauth!.status).toBe('Present');
    expect(settings!.oauth!.subscriptionType).toBe('pro');
  });

  it('should map oAuthStatus ReLoginNeeded straight through', () => {
    // Arrange
    service.loadSettings();
    flushLoadSettings(httpMock, {}, {
      authMode: 'OAuth',
      oAuthStatus: 'ReLoginNeeded',
    });

    // Assert
    const settings = service.authSettings();
    expect(settings!.oauth!.status).toBe('ReLoginNeeded');
  });

  it('should map oAuthStatus NotConfigured straight through', () => {
    // Arrange
    service.loadSettings();
    flushLoadSettings(httpMock, {}, {
      authMode: 'OAuth',
      oAuthStatus: 'NotConfigured',
    });

    // Assert
    const settings = service.authSettings();
    expect(settings!.oauth!.status).toBe('NotConfigured');
  });

  // Cycle 6: updateAuthMode calls PUT /api/credentials/auth
  it('should PUT to /api/credentials/auth when updateAuthMode is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateAuthMode('api_key', 'my-api-key');
    const req = httpMock.expectOne('/api/credentials/auth');

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ mode: 'api_key', apiKey: 'my-api-key' });
    req.flush(buildCredentialsResponse());
  });

  it('should set saving to true while updateAuthMode is in flight', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateAuthMode('api_key', 'my-api-key');

    // Assert — before flush
    expect(service.saving()).toBe(true);
    httpMock.expectOne('/api/credentials/auth').flush(buildCredentialsResponse());
  });

  it('should set saving to false and saveSuccess to true after updateAuthMode succeeds', () => {
    // Arrange
    service.updateAuthMode('api_key', 'my-api-key');
    httpMock.expectOne('/api/credentials/auth').flush(buildCredentialsResponse());

    // Assert
    expect(service.saving()).toBe(false);
    expect(service.saveSuccess()).toBe(true);
    expect(service.saveError()).toBeNull();
  });

  it('should set saveError when updateAuthMode fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateAuthMode('api_key', 'my-api-key');
    httpMock.expectOne('/api/credentials/auth').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.saveError()).not.toBeNull();
    expect(service.saving()).toBe(false);
    expect(service.saveSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/credentials/auth' }));
  });

  it('should set saveError to a fixed user-facing string when updateAuthMode fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateAuthMode('api_key', 'my-api-key');
    httpMock.expectOne('/api/credentials/auth').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.saveError()).toBe('Failed to save settings');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/credentials/auth' }));
  });

  // Cycle 7: updateAuthMode without apiKey (oauth mode)
  it('should PUT without apiKey when updateAuthMode is called with oauth mode', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateAuthMode('oauth');
    const req = httpMock.expectOne('/api/credentials/auth');

    // Assert
    expect(req.request.body).toEqual({ mode: 'oauth' });
    req.flush(buildCredentialsResponse({ authMode: 'OAuth', oAuthStatus: 'Present' }));
  });

  // markOAuthConfigured: calls PUT /api/credentials/auth with { mode: 'oauth' }
  it('should PUT to /api/credentials/auth with mode oauth when markOAuthConfigured is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.markOAuthConfigured();
    const req = httpMock.expectOne('/api/credentials/auth');

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ mode: 'oauth' });
    req.flush(buildCredentialsResponse({ authMode: 'OAuth', oAuthStatus: 'NotConfigured' }));
  });

  it('should update authSettings after markOAuthConfigured succeeds', () => {
    // Arrange
    service.markOAuthConfigured();
    httpMock.expectOne('/api/credentials/auth').flush(buildCredentialsResponse({
      authMode: 'OAuth',
      oAuthStatus: 'Present',
    }));

    // Assert
    const settings = service.authSettings();
    expect(settings!.mode).toBe('oauth');
    expect(settings!.oauth!.status).toBe('Present');
  });

  // Cycle 8b: loadSettings resets stale signals
  it('should reset saveSuccess, saveError, saving, and switching when loadSettings is called', () => {
    // Arrange — put signals into a dirty state
    service.saveSuccess.set(true);
    service.saving.set(true);
    service.switching.set(true);
    (service as unknown as { _saveErrorSignal: WritableSignal<string | null> })._saveErrorSignal.set('old error');
    (service as unknown as { _switchErrorSignal: WritableSignal<string | null> })._switchErrorSignal.set('old switch error');

    // Act
    service.loadSettings();

    // Assert — all cleared before the response arrives
    expect(service.saveSuccess()).toBe(false);
    expect(service.saving()).toBe(false);
    expect(service.switching()).toBe(false);
    expect(service.saveError()).toBeNull();
    expect(service.switchError()).toBeNull();

    flushLoadSettings(httpMock);
  });

  // Cycle 10: loadSettings populates workerLimits signal
  it('should populate workerLimits from loadSettings response', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, { maxConcurrent: 5, timeoutMinutes: 90 });

    // Assert
    const limits = service.workerLimits();
    expect(limits).not.toBeNull();
    expect(limits!.maxConcurrent).toBe(5);
    expect(limits!.timeoutMinutes).toBe(90);
  });

  it('should start with null workerLimits', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    // (no action — testing initial state)

    // Assert
    expect(service.workerLimits()).toBeNull();
  });

  // Cycle 11: updateWorkerLimits sends PUT and updates signal on success
  it('should PUT to /api/settings/limits when updateWorkerLimits is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateWorkerLimits(3, 120);
    const req = httpMock.expectOne('/api/settings/limits');

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ maxConcurrent: 3, timeoutMinutes: 120 });
    req.flush(buildSettingsResponse({ maxConcurrent: 3, timeoutMinutes: 120 }));
  });

  it('should set savingLimits to true while updateWorkerLimits is in flight', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateWorkerLimits(3, 120);

    // Assert — before flush
    expect(service.savingLimits()).toBe(true);
    httpMock.expectOne('/api/settings/limits').flush(buildSettingsResponse({ maxConcurrent: 3, timeoutMinutes: 120 }));
  });

  it('should update workerLimits and set saveLimitsSuccess to true after updateWorkerLimits succeeds', () => {
    // Arrange
    service.updateWorkerLimits(3, 120);
    httpMock.expectOne('/api/settings/limits').flush(buildSettingsResponse({ maxConcurrent: 3, timeoutMinutes: 120 }));

    // Assert
    expect(service.savingLimits()).toBe(false);
    expect(service.saveLimitsSuccess()).toBe(true);
    expect(service.saveLimitsError()).toBeNull();
    expect(service.workerLimits()!.maxConcurrent).toBe(3);
    expect(service.workerLimits()!.timeoutMinutes).toBe(120);
  });

  // Cycle 12: updateWorkerLimits sets error signal on failure
  it('should set saveLimitsError when updateWorkerLimits fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateWorkerLimits(3, 120);
    httpMock.expectOne('/api/settings/limits').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.saveLimitsError()).not.toBeNull();
    expect(service.savingLimits()).toBe(false);
    expect(service.saveLimitsSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/limits' }));
  });

  it('should set saveLimitsError to a fixed user-facing string when updateWorkerLimits fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateWorkerLimits(3, 120);
    httpMock.expectOne('/api/settings/limits').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.saveLimitsError()).toBe('Failed to save worker limits');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/limits' }));
  });

  // Cycle 13: signal state transitions for limits
  it('should clear saveLimitsError and saveLimitsSuccess when updateWorkerLimits is called', () => {
    // Arrange — put signals into dirty state
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.updateWorkerLimits(1, 60);
    httpMock.expectOne('/api/settings/limits').flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });
    expect(service.saveLimitsError()).not.toBeNull();

    // Act — call again
    service.updateWorkerLimits(2, 90);

    // Assert — cleared before request completes
    expect(service.saveLimitsError()).toBeNull();
    expect(service.saveLimitsSuccess()).toBe(false);
    expect(service.savingLimits()).toBe(true);
    httpMock.expectOne('/api/settings/limits').flush(buildSettingsResponse({ maxConcurrent: 2, timeoutMinutes: 90 }));
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings/limits' }));
  });

  it('should reset limits signals in loadSettings', () => {
    // Arrange — put signals into dirty state via public API
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.updateWorkerLimits(1, 60);
    httpMock.expectOne('/api/settings/limits').flush(buildSettingsResponse({ maxConcurrent: 1, timeoutMinutes: 60 }));
    // saveLimitsSuccess is now true; force an error state for saveLimitsError
    service.updateWorkerLimits(99999, 60);
    httpMock.expectOne('/api/settings/limits').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Act
    service.loadSettings();

    // Assert — cleared before the response arrives
    expect(service.saveLimitsSuccess()).toBe(false);
    expect(service.savingLimits()).toBe(false);
    expect(service.saveLimitsError()).toBeNull();

    flushLoadSettings(httpMock, { maxConcurrent: 1, timeoutMinutes: 60 });
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/limits' }));
  });

  // Cycle 9: updateAuthMode updates authSettings on success
  it('should update authSettings signal after updateAuthMode succeeds', () => {
    // Arrange — first load settings
    service.loadSettings();
    flushLoadSettings(httpMock, {}, { authMode: 'ApiKey', oAuthStatus: 'NotConfigured' });
    expect(service.authSettings()!.mode).toBe('api_key');

    // Act — switch to oauth
    service.updateAuthMode('oauth');
    httpMock.expectOne('/api/credentials/auth').flush(buildCredentialsResponse({
      authMode: 'OAuth',
      oAuthStatus: 'Present',
      subscriptionType: 'pro',
    }));

    // Assert
    expect(service.authSettings()!.mode).toBe('oauth');
  });

  // Dispatch integration: loadSettings calls dispatchService.updateFromSettings
  it('should update dispatchService state after loadSettings succeeds', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, {
      isDispatchPaused: true,
      usageLimitResetsAt: '2026-07-01T12:00:00Z',
    });

    // Assert
    expect(dispatchService.isDispatchPaused()).toBe(true);
    expect(dispatchService.usageLimitResetsAt()).toBe('2026-07-01T12:00:00Z');
  });

  // Dispatch settings signals: initial state
  it('should start with false savingDispatch, false saveDispatchSuccess, and null saveDispatchError', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    // (no action — testing initial state)

    // Assert
    expect(service.savingDispatch()).toBe(false);
    expect(service.saveDispatchSuccess()).toBe(false);
    expect(service.saveDispatchError()).toBeNull();
  });

  // updateDispatchSettings: sends PUT to /api/settings/dispatch
  it('should PUT to /api/settings/dispatch when updateDispatchSettings is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateDispatchSettings(true, 60, 30);
    const req = httpMock.expectOne('/api/settings/dispatch');

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ autoResumeOnUsageReset: true, probeIntervalMinutes: 60, pollIntervalSeconds: 30 });
    req.flush(buildSettingsResponse({ autoResumeOnUsageReset: true }));
  });

  it('should set savingDispatch to true while updateDispatchSettings is in flight', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateDispatchSettings(false, 60, 30);

    // Assert — before flush
    expect(service.savingDispatch()).toBe(true);
    httpMock.expectOne('/api/settings/dispatch').flush(buildSettingsResponse());
  });

  it('should set saveDispatchSuccess to true and savingDispatch false after updateDispatchSettings succeeds', () => {
    // Arrange
    service.updateDispatchSettings(true, 60, 30);
    httpMock.expectOne('/api/settings/dispatch').flush(buildSettingsResponse({
      autoResumeOnUsageReset: true,
      isDispatchPaused: false,
    }));

    // Assert
    expect(service.savingDispatch()).toBe(false);
    expect(service.saveDispatchSuccess()).toBe(true);
    expect(service.saveDispatchError()).toBeNull();
  });

  it('should update dispatchService state after updateDispatchSettings succeeds', () => {
    // Arrange
    service.updateDispatchSettings(true, 60, 30);
    httpMock.expectOne('/api/settings/dispatch').flush(buildSettingsResponse({
      isDispatchPaused: true,
      usageLimitResetsAt: '2026-08-01T00:00:00Z',
    }));

    // Assert
    expect(dispatchService.isDispatchPaused()).toBe(true);
    expect(dispatchService.usageLimitResetsAt()).toBe('2026-08-01T00:00:00Z');
  });

  it('should set saveDispatchError when updateDispatchSettings fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateDispatchSettings(true, 60, 30);
    httpMock.expectOne('/api/settings/dispatch').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.saveDispatchError()).not.toBeNull();
    expect(service.savingDispatch()).toBe(false);
    expect(service.saveDispatchSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/dispatch' }));
  });

  it('should set saveDispatchError to a fixed user-facing string when updateDispatchSettings fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateDispatchSettings(true, 60, 30);
    httpMock.expectOne('/api/settings/dispatch').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.saveDispatchError()).toBe('Failed to save dispatch settings');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/dispatch' }));
  });

  it('should reset dispatch signals in loadSettings', () => {
    // Arrange — put signals into dirty state
    service.updateDispatchSettings(true, 60, 30);
    httpMock.expectOne('/api/settings/dispatch').flush(buildSettingsResponse());
    expect(service.saveDispatchSuccess()).toBe(true);

    // Act
    service.loadSettings();

    // Assert — cleared before the response arrives
    expect(service.saveDispatchSuccess()).toBe(false);
    expect(service.savingDispatch()).toBe(false);
    expect(service.saveDispatchError()).toBeNull();

    flushLoadSettings(httpMock);
  });

  // Worker image flags: initial signal state
  it('should start with null workerImageFlags, Idle imageBuildStatus, null imageBuildLogTail', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    // (no action — testing initial state)

    // Assert
    expect(service.workerImageFlags()).toBeNull();
    expect(service.imageBuildStatus()).toBe('Idle');
    expect(service.imageBuildLogTail()).toBeNull();
    expect(service.savingImageFlags()).toBe(false);
    expect(service.saveImageFlagsError()).toBeNull();
  });

  it('should populate nestedDockerEnabled from loadSettings response', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, { nestedDockerEnabled: true });

    // Assert
    expect(service.nestedDockerEnabled()).toBe(true);
  });

  it('should PUT the switch to /api/settings/nested-docker when updateNestedDocker is called', () => {
    // Act
    service.updateNestedDocker(true);
    const req = httpMock.expectOne('/api/settings/nested-docker');

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ enabled: true });
    req.flush(buildSettingsResponse({ nestedDockerEnabled: true }));
  });

  it('should set savingNestedDocker to true while updateNestedDocker is in flight', () => {
    // Act
    service.updateNestedDocker(true);

    // Assert — before flush
    expect(service.savingNestedDocker()).toBe(true);
    httpMock.expectOne('/api/settings/nested-docker').flush(buildSettingsResponse({ nestedDockerEnabled: true }));
  });

  it('should store the saved switch and report success after updateNestedDocker succeeds', () => {
    // Act
    service.updateNestedDocker(true);
    httpMock.expectOne('/api/settings/nested-docker').flush(buildSettingsResponse({ nestedDockerEnabled: true }));

    // Assert
    expect(service.nestedDockerEnabled()).toBe(true);
    expect(service.savingNestedDocker()).toBe(false);
    expect(service.saveNestedDockerSuccess()).toBe(true);
    expect(service.saveNestedDockerError()).toBeNull();
  });

  it('should leave the image build status and image save state untouched when updateNestedDocker succeeds', () => {
    // Act
    service.updateNestedDocker(true);
    httpMock.expectOne('/api/settings/nested-docker').flush(buildSettingsResponse({ nestedDockerEnabled: true, imageBuildStatus: 'Building' }));

    // Assert
    expect(service.imageBuildStatus()).toBe('Idle');
    expect(service.saveImageFlagsSuccess()).toBe(false);
  });

  it('should set saveNestedDockerError and keep success false when updateNestedDocker fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateNestedDocker(true);
    httpMock.expectOne('/api/settings/nested-docker').flush('Server Error', { status: 500, statusText: 'Internal Server Error' });

    // Assert
    expect(service.saveNestedDockerError()).not.toBeNull();
    expect(service.saveNestedDockerSuccess()).toBe(false);
    expect(service.savingNestedDocker()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings/nested-docker' }));
  });

  it('should PUT the switch to /api/settings/self-improvement and store the response', () => {
    // Act
    service.updateSelfImprovement(true);
    const req = httpMock.expectOne('/api/settings/self-improvement');
    const savingDuring = service.savingSelfImprovement();
    req.flush(buildSettingsResponse({ selfImprovementEnabled: true }));

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ enabled: true });
    expect(savingDuring).toBe(true);
    expect(service.settings()?.selfImprovementEnabled).toBe(true);
    expect(service.savingSelfImprovement()).toBe(false);
    expect(service.saveSelfImprovementSuccess()).toBe(true);
    expect(service.saveSelfImprovementError()).toBeNull();
  });

  it('should show the problem detail when updateSelfImprovement fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateSelfImprovement(true);
    httpMock
      .expectOne('/api/settings/self-improvement')
      .flush({ detail: 'Choose the Foundry repository first' }, { status: 400, statusText: 'Bad Request' });

    // Assert
    expect(service.saveSelfImprovementError()).toBe('Choose the Foundry repository first');
    expect(service.saveSelfImprovementSuccess()).toBe(false);
    expect(service.savingSelfImprovement()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400 }));
  });

  it('should PUT the repository id to /api/settings/foundry-repository and store the response', () => {
    // Act
    service.updateFoundryRepository('repo-1');
    const req = httpMock.expectOne('/api/settings/foundry-repository');
    req.flush(buildSettingsResponse({ foundryRepositoryId: 'repo-1' }));

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ repositoryId: 'repo-1' });
    expect(service.settings()?.foundryRepositoryId).toBe('repo-1');
    expect(service.saveFoundryRepositorySuccess()).toBe(true);
  });

  it('should PUT a null repository id when the Foundry repository is cleared', () => {
    // Act
    service.updateFoundryRepository(null);
    const req = httpMock.expectOne('/api/settings/foundry-repository');
    req.flush(buildSettingsResponse({ foundryRepositoryId: null }));

    // Assert
    expect(req.request.body).toEqual({ repositoryId: null });
    expect(service.settings()?.foundryRepositoryId).toBeNull();
  });

  it('should set a fallback error when updateFoundryRepository fails without a detail', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateFoundryRepository('repo-1');
    httpMock.expectOne('/api/settings/foundry-repository').flush('boom', { status: 500, statusText: 'Server Error' });

    // Assert
    expect(service.saveFoundryRepositoryError()).toBe('Failed to save the Foundry repository');
    expect(service.savingFoundryRepository()).toBe(false);
    expect(consoleError).toHaveBeenCalled();
  });

  it('should populate imageTag from loadSettings response', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, { imageTag: 'foundry-worker:1.2.3' });

    // Assert
    const flags = service.workerImageFlags();
    expect(flags!.imageTag).toBe('foundry-worker:1.2.3');
  });

  it('should populate buildEnabled from loadSettings response', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, { buildEnabled: false });

    // Assert
    const flags = service.workerImageFlags();
    expect(flags!.buildEnabled).toBe(false);
  });

  it('should include imageTag and buildEnabled in the PUT body when updateWorkerImageFlags is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:2.0.0', buildEnabled: false });
    const req = httpMock.expectOne('/api/settings/worker-image');

    // Assert
    expect(req.request.body.imageTag).toBe('foundry-worker:2.0.0');
    expect(req.request.body.buildEnabled).toBe(false);
    req.flush(buildSettingsResponse({ imageTag: 'foundry-worker:2.0.0', buildEnabled: false }));
  });

  // loadSettings sets imageBuildStatus from response
  it('should populate imageBuildStatus from loadSettings response', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, { imageBuildStatus: 'Building' });

    // Assert
    expect(service.imageBuildStatus()).toBe('Building');
  });

  // loadSettings sets imageBuildLogTail from lastImageBuildError when status is Failed
  it('should set imageBuildLogTail from lastImageBuildError when status is Failed', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, {
      imageBuildStatus: 'Failed',
      lastImageBuildError: 'Step 3/5 FAILED',
    });

    // Assert
    expect(service.imageBuildLogTail()).toBe('Step 3/5 FAILED');
  });

  // updateWorkerImageFlags calls PUT /api/settings/worker-image
  it('should PUT to /api/settings/worker-image when updateWorkerImageFlags is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    const req = httpMock.expectOne('/api/settings/worker-image');

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ imageTag: 'foundry-worker:local', buildEnabled: true });
    req.flush(buildSettingsResponse());
  });

  it('should set savingImageFlags to true while updateWorkerImageFlags is in flight', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });

    // Assert — before flush
    expect(service.savingImageFlags()).toBe(true);
    httpMock.expectOne('/api/settings/worker-image').flush(buildSettingsResponse());
  });

  it('should update workerImageFlags and clear savingImageFlags after updateWorkerImageFlags succeeds', () => {
    // Arrange
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    httpMock.expectOne('/api/settings/worker-image').flush(buildSettingsResponse({
      imageTag: 'foundry-worker:local',
      buildEnabled: false,
    }));

    // Assert
    expect(service.savingImageFlags()).toBe(false);
    expect(service.saveImageFlagsError()).toBeNull();
    expect(service.workerImageFlags()!.buildEnabled).toBe(false);
  });

  it('should set saveImageFlagsSuccess to true after updateWorkerImageFlags succeeds', () => {
    // Arrange
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    httpMock.expectOne('/api/settings/worker-image').flush(buildSettingsResponse());

    // Assert
    expect(service.saveImageFlagsSuccess()).toBe(true);
  });

  it('should keep saveImageFlagsSuccess false when updateWorkerImageFlags fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    httpMock.expectOne('/api/settings/worker-image').flush('Server Error', { status: 500, statusText: 'Internal Server Error' });

    // Assert
    expect(service.saveImageFlagsSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings/worker-image' }));
  });

  it('should reset saveImageFlagsSuccess in loadSettings', () => {
    // Arrange — put success signal into true state
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    httpMock.expectOne('/api/settings/worker-image').flush(buildSettingsResponse());
    expect(service.saveImageFlagsSuccess()).toBe(true);

    // Act
    service.loadSettings();

    // Assert — cleared before the response arrives
    expect(service.saveImageFlagsSuccess()).toBe(false);
    flushLoadSettings(httpMock);
  });

  it('should set saveImageFlagsError when updateWorkerImageFlags fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    httpMock.expectOne('/api/settings/worker-image').flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });

    // Assert
    expect(service.saveImageFlagsError()).not.toBeNull();
    expect(service.savingImageFlags()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings/worker-image' }));
  });

  it('should set saveImageFlagsError to a fixed user-facing string when updateWorkerImageFlags fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    httpMock.expectOne('/api/settings/worker-image').flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });

    // Assert
    expect(service.saveImageFlagsError()).toBe('Failed to save worker image settings');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings/worker-image' }));
  });

  // retryImageBuild calls POST /api/settings/worker-image/retry
  it('should POST to /api/settings/worker-image/retry when retryImageBuild is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.retryImageBuild();
    const req = httpMock.expectOne('/api/settings/worker-image/retry');

    // Assert
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toBeNull();
    req.flush(buildSettingsResponse({ imageBuildStatus: 'Building' }));
  });

  it('should update imageBuildStatus after retryImageBuild succeeds', () => {
    // Arrange
    service.retryImageBuild();
    httpMock.expectOne('/api/settings/worker-image/retry').flush(buildSettingsResponse({ imageBuildStatus: 'Building' }));

    // Assert
    expect(service.imageBuildStatus()).toBe('Building');
  });

  it('should set savingImageFlags to true while retryImageBuild is in flight', () => {
    // Arrange / Act
    service.retryImageBuild();

    // Assert — before flush
    expect(service.savingImageFlags()).toBe(true);
    httpMock.expectOne('/api/settings/worker-image/retry').flush(buildSettingsResponse({ imageBuildStatus: 'Building' }));
  });

  it('should clear savingImageFlags after retryImageBuild succeeds', () => {
    // Arrange
    service.retryImageBuild();
    httpMock.expectOne('/api/settings/worker-image/retry').flush(buildSettingsResponse({ imageBuildStatus: 'Building' }));

    // Assert
    expect(service.savingImageFlags()).toBe(false);
  });

  it('should set saveImageFlagsError when retryImageBuild fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.retryImageBuild();
    httpMock.expectOne('/api/settings/worker-image/retry').flush('Server Error', { status: 500, statusText: 'Internal Server Error' });

    // Assert
    expect(service.saveImageFlagsError()).toBe('Failed to save worker image settings');
    expect(service.savingImageFlags()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings/worker-image/retry' }));
  });

  it('should clear imageBuildLogTail when loadSettings returns Idle after a Failed state', () => {
    // Arrange — seed Failed state via loadSettings
    service.loadSettings();
    flushLoadSettings(httpMock, { imageBuildStatus: 'Failed', lastImageBuildError: 'some error' });
    expect(service.imageBuildLogTail()).toBe('some error');

    // Act — reload with Idle
    service.loadSettings();
    flushLoadSettings(httpMock, { imageBuildStatus: 'Idle', lastImageBuildError: null });

    // Assert
    expect(service.imageBuildStatus()).toBe('Idle');
    expect(service.imageBuildLogTail()).toBeNull();
  });

  // retryImageBuild resets saveImageFlagsSuccess
  it('should reset saveImageFlagsSuccess to false when retryImageBuild is called', () => {
    // Arrange — drive saveImageFlagsSuccess to true via updateWorkerImageFlags
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    httpMock.expectOne('/api/settings/worker-image').flush(buildSettingsResponse());
    expect(service.saveImageFlagsSuccess()).toBe(true);

    // Act
    service.retryImageBuild();

    // Assert — cleared before the response arrives
    expect(service.saveImageFlagsSuccess()).toBe(false);
    httpMock.expectOne('/api/settings/worker-image/retry').flush(buildSettingsResponse({ imageBuildStatus: 'Building' }));
  });

  // hasUsableImage signal
  it('should start with hasUsableImage unknown', () => {
    // Arrange / Act — (no action — testing initial state)

    // Assert
    expect(service.hasUsableImage()).toBeNull();
  });

  it('should set hasUsableImage true when loadSettings response has hasUsableImage true', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, { hasUsableImage: true });

    // Assert
    expect(service.hasUsableImage()).toBe(true);
  });

  it('should keep hasUsableImage false when loadSettings response has hasUsableImage false', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.loadSettings();
    flushLoadSettings(httpMock, { hasUsableImage: false });

    // Assert
    expect(service.hasUsableImage()).toBe(false);
  });

  it('should set hasUsableImage true after retryImageBuild response has hasUsableImage true', () => {
    // Arrange
    service.retryImageBuild();

    // Act
    httpMock.expectOne('/api/settings/worker-image/retry').flush(
      buildSettingsResponse({ imageBuildStatus: 'Idle', hasUsableImage: true })
    );

    // Assert
    expect(service.hasUsableImage()).toBe(true);
  });

  it('should set hasUsableImage from updateWorkerImageFlags response', () => {
    // Arrange
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });

    // Act
    httpMock.expectOne('/api/settings/worker-image').flush(buildSettingsResponse({ hasUsableImage: true }));

    // Assert
    expect(service.hasUsableImage()).toBe(true);
  });

  // loadSettings resets image signals
  it('should reset image signals in loadSettings', () => {
    // Arrange — (service initialized by test setup)

    // Act
    service.loadSettings();

    // Assert — cleared before the response arrives
    expect(service.savingImageFlags()).toBe(false);
    expect(service.saveImageFlagsError()).toBeNull();

    flushLoadSettings(httpMock);
  });

  // Login-flow signals: initial state
  it('should start with null loginPhase, null loginUrl, null loginError, false codeSubmitting', () => {
    // Arrange / Act — (no action — testing initial state)

    // Assert
    expect(service.loginPhase()).toBeNull();
    expect(service.loginUrl()).toBeNull();
    expect(service.loginError()).toBeNull();
    expect(service.codeSubmitting()).toBe(false);
  });

  // startLogin: POSTs /api/credentials/login/start
  it('should POST to /api/credentials/login/start when startLogin is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.startLogin();
    const req = httpMock.expectOne('/api/credentials/login/start');

    // Assert
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toBeNull();
    req.flush({ sessionId: 'session-1' }, { status: 202, statusText: 'Accepted' });
  });

  it('should set loginPhase to Starting optimistically when startLogin is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.startLogin();

    // Assert — before flush
    expect(service.loginPhase()).toBe('Starting');
    httpMock.expectOne('/api/credentials/login/start').flush({ sessionId: 'session-1' }, { status: 202, statusText: 'Accepted' });
  });

  it('should reset loginPhase to null and set startLoginError when startLogin fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.startLogin();
    httpMock.expectOne('/api/credentials/login/start').flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });

    // Assert
    expect(service.loginPhase()).toBeNull();
    expect(service.startLoginError()).toBe('Failed to start login');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/credentials/login/start' }));
  });


  // submitLoginCode: POSTs /api/credentials/login/code
  it('should POST to /api/credentials/login/code when submitLoginCode is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.submitLoginCode('my-code-123');
    const req = httpMock.expectOne('/api/credentials/login/code');

    // Assert
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ code: 'my-code-123' });
    req.flush(null);
  });

  it('should set codeSubmitting to true and loginPhase to SigningIn optimistically when submitLoginCode is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.submitLoginCode('my-code-123');

    // Assert — before flush
    expect(service.codeSubmitting()).toBe(true);
    expect(service.loginPhase()).toBe('SigningIn');
    httpMock.expectOne('/api/credentials/login/code').flush(null);
  });

  // Cycle: updateAllowedProviderHosts — PUT body and success path
  it('should PUT to /api/settings/allowed-provider-hosts with { hosts } body when updateAllowedProviderHosts is called', () => {
    // Arrange
    // (service initialized by test setup)

    // Act
    service.updateAllowedProviderHosts(['github.com', 'gitlab.com']);
    const req = httpMock.expectOne('/api/settings/allowed-provider-hosts');

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ hosts: ['github.com', 'gitlab.com'] });
    req.flush(buildSettingsResponse({ allowedProviderHosts: ['github.com', 'gitlab.com'] }));
  });

  it('should update allowedProviderHosts signal and set saveHostsSuccess to true after updateAllowedProviderHosts succeeds', () => {
    // Arrange
    service.updateAllowedProviderHosts(['github.com']);
    httpMock.expectOne('/api/settings/allowed-provider-hosts').flush(
      buildSettingsResponse({ allowedProviderHosts: ['github.com'] })
    );

    // Assert
    expect(service.savingHosts()).toBe(false);
    expect(service.saveHostsSuccess()).toBe(true);
    expect(service.saveHostsError()).toBeNull();
    expect(service.allowedProviderHosts()).toEqual(['github.com']);
  });

  it('should set savingHosts to true while updateAllowedProviderHosts is in flight', () => {
    // Arrange / Act
    service.updateAllowedProviderHosts(['github.com']);

    // Assert — before flush
    expect(service.savingHosts()).toBe(true);
    httpMock.expectOne('/api/settings/allowed-provider-hosts').flush(
      buildSettingsResponse({ allowedProviderHosts: ['github.com'] })
    );
  });

  it('should surface the server message when updateAllowedProviderHosts fails with a ProblemDetails body', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateAllowedProviderHosts(['not-a-valid-host']);
    httpMock.expectOne('/api/settings/allowed-provider-hosts').flush(
      { type: 'tag:foundry,2026:problems/Settings.InvalidHost', title: 'Bad Request', status: 400, detail: 'Host "not-a-valid-host" is not an allowed domain' },
      { status: 400, statusText: 'Bad Request' }
    );

    // Assert
    expect(service.saveHostsError()).toBe('Host "not-a-valid-host" is not an allowed domain');
    expect(service.savingHosts()).toBe(false);
    expect(service.saveHostsSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/allowed-provider-hosts' }));
  });

  it('should fall back to the generic constant when updateAllowedProviderHosts fails with a non-string error body', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateAllowedProviderHosts(['host.example']);
    httpMock.expectOne('/api/settings/allowed-provider-hosts').flush(
      { title: 'Bad Request' },
      { status: 400, statusText: 'Bad Request' }
    );

    // Assert
    expect(service.saveHostsError()).toBe('Failed to save provider hosts');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/allowed-provider-hosts' }));
  });

  it('should fall back to the generic constant when updateAllowedProviderHosts fails with an empty string body', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.updateAllowedProviderHosts(['host.example']);
    httpMock.expectOne('/api/settings/allowed-provider-hosts').flush(
      '',
      { status: 400, statusText: 'Bad Request' }
    );

    // Assert
    expect(service.saveHostsError()).toBe('Failed to save provider hosts');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/allowed-provider-hosts' }));
  });

  it('should reset hosts signals in loadSettings', () => {
    // Arrange — put signals into dirty state
    service.updateAllowedProviderHosts(['github.com']);
    httpMock.expectOne('/api/settings/allowed-provider-hosts').flush(
      buildSettingsResponse({ allowedProviderHosts: ['github.com'] })
    );
    expect(service.saveHostsSuccess()).toBe(true);

    // Act
    service.loadSettings();

    // Assert — cleared before the response arrives
    expect(service.saveHostsSuccess()).toBe(false);
    expect(service.savingHosts()).toBe(false);
    expect(service.saveHostsError()).toBeNull();

    flushLoadSettings(httpMock, { allowedProviderHosts: ['github.com'] });
  });

  it('should seed allowedProviderHosts from the GET /api/settings response', () => {
    // Arrange
    service.loadSettings();

    // Act
    flushLoadSettings(httpMock, { allowedProviderHosts: ['github.com', 'gitlab.example.com'] });

    // Assert
    expect(service.allowedProviderHosts()).toEqual(['github.com', 'gitlab.example.com']);
  });

  it('should default allowedProviderHosts to empty array when GET /api/settings omits the field', () => {
    // Arrange
    service.loadSettings();

    // Act
    flushLoadSettings(httpMock, {});

    // Assert
    expect(service.allowedProviderHosts()).toEqual([]);
  });

});

describe('SettingsService — SignalR login session', () => {
  afterEach(() => TestBed.resetTestingModule());

  function setupWithSignalR() {
    const mockSignalR = createMockSignalRService();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        DispatchService,
        { provide: SystemSignalRService, useValue: mockSignalR },
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    return {
      service: TestBed.inject(SettingsService),
      httpMock: TestBed.inject(HttpTestingController),
      mockSignalR,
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

  function buildSettingsResponse(overrides: Record<string, unknown> = {}): Record<string, unknown> {
    return {
      maxConcurrent: 3,
      timeoutMinutes: 60,
      usageLimitResetsAt: null,
      isDispatchPaused: false,
      autoResumeOnUsageReset: true,
      imageTag: 'foundry-worker:local',
      buildEnabled: true,
      nestedDockerEnabled: false,
      imageBuildStatus: 'Idle',
      lastImageBuildError: null,
      hasUsableImage: false,
      nextRetryAt: null,
      attempt: 0,
      ...overrides,
    };
  }

  function flushSettings(httpMock: HttpTestingController, settingsOverrides: Record<string, unknown> = {}, credentialsOverrides: Record<string, unknown> = {}): void {
    httpMock.expectOne('/api/settings').flush(buildSettingsResponse(settingsOverrides));
    httpMock.expectOne('/api/credentials').flush(buildCredentialsResponse(credentialsOverrides));
  }

  // Cycle: SignalR WaitingForAuthorization update sets loginPhase and loginUrl
  it('should set loginPhase and loginUrl when SignalR pushes WaitingForAuthorization', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();

    // Act
    mockSignalR.loginSessionUpdate.next({
      sessionId: 'session-1',
      phase: 'WaitingForAuthorization',
      authorizationUrl: 'https://claude.ai/oauth/authorize?q=abc',
      failureReason: null,
      failureMessage: null,
    });

    // Assert
    expect(service.loginPhase()).toBe('WaitingForAuthorization');
    expect(service.loginUrl()).toBe('https://claude.ai/oauth/authorize?q=abc');
    httpMock.verify();
  });

  // Cycle: SignalR Failed sets loginError
  it('should set loginError when SignalR pushes Failed with failure reason', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();

    // Act
    mockSignalR.loginSessionUpdate.next({
      sessionId: 'session-1',
      phase: 'Failed',
      authorizationUrl: null,
      failureReason: 'InvalidCode',
      failureMessage: null,
    });

    // Assert
    expect(service.loginPhase()).toBe('Failed');
    expect(service.loginError()).toBe('InvalidCode');
    httpMock.verify();
  });

  // Cycle: startLogin clears stale loginError and loginUrl before the POST
  it('should clear loginUrl and loginError when startLogin is called', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    mockSignalR.loginSessionUpdate.next({
      sessionId: 's1',
      phase: 'Failed',
      authorizationUrl: null,
      failureReason: 'InvalidCode',
      failureMessage: null,
    });
    expect(service.loginError()).toBe('InvalidCode');

    // Act
    service.startLogin();

    // Assert
    expect(service.loginUrl()).toBeNull();
    expect(service.loginError()).toBeNull();
    httpMock.expectOne('/api/credentials/login/start').flush({ sessionId: 'session-1' }, { status: 202, statusText: 'Accepted' });
  });

  // Cycle: SignalR Succeeded triggers a settings reload
  it('should reload settings when SignalR pushes Succeeded', () => {
    // Arrange
    const { httpMock, mockSignalR } = setupWithSignalR();

    // Act
    mockSignalR.loginSessionUpdate.next({
      sessionId: 'session-1',
      phase: 'Succeeded',
      authorizationUrl: null,
      failureReason: null,
      failureMessage: null,
    });

    // Assert — settings reload is triggered (both endpoints)
    flushSettings(httpMock);
  });

  // Finding 1: loginPhase cleared after Succeeded settings reload
  it('should clear loginPhase to null after the settings reload completes on Succeeded', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    service.startLogin();
    httpMock.expectOne('/api/credentials/login/start').flush({ sessionId: 's1' }, { status: 202, statusText: 'Accepted' });

    // Act — SignalR Succeeded
    mockSignalR.loginSessionUpdate.next({
      sessionId: 's1',
      phase: 'Succeeded',
      authorizationUrl: null,
      failureReason: null,
      failureMessage: null,
    });

    // loginPhase is set to Succeeded before the reload
    expect(service.loginPhase()).toBe('Succeeded');

    // Flush the settings reload
    flushSettings(httpMock, {}, {
      authMode: 'OAuth',
      oAuthStatus: 'Present',
    });

    // Assert — phase cleared to null after reload
    expect(service.loginPhase()).toBeNull();
  });

  // Cycle: SignalR SigningIn clears codeSubmitting (because server confirmed it)
  it('should clear codeSubmitting when SignalR pushes SigningIn', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();

    // Act — submit code (sets codeSubmitting optimistically)
    service.submitLoginCode('a-code');
    httpMock.expectOne('/api/credentials/login/code').flush(null);

    // Simulate SignalR echo of SigningIn
    mockSignalR.loginSessionUpdate.next({
      sessionId: 'session-1',
      phase: 'SigningIn',
      authorizationUrl: null,
      failureReason: null,
      failureMessage: null,
    });

    // Assert
    expect(service.codeSubmitting()).toBe(false);
    expect(service.loginPhase()).toBe('SigningIn');
    httpMock.verify();
  });

  // Cycle: submitLoginCode HTTP error reverts optimistic SigningIn phase
  it('should revert loginPhase to WaitingForAuthorization when submitLoginCode HTTP call fails', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    mockSignalR.loginSessionUpdate.next({
      sessionId: 's1',
      phase: 'WaitingForAuthorization',
      authorizationUrl: 'https://claude.ai',
      failureReason: null,
      failureMessage: null,
    });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.submitLoginCode('bad-code');
    httpMock.expectOne('/api/credentials/login/code').flush('Unprocessable', {
      status: 422,
      statusText: 'Unprocessable Entity',
    });

    // Assert
    expect(service.codeSubmitting()).toBe(false);
    expect(service.loginPhase()).toBe('WaitingForAuthorization');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 422, url: '/api/credentials/login/code' }));
  });

  function pushWaiting(mockSignalR: ReturnType<typeof createMockSignalRService>): void {
    mockSignalR.loginSessionUpdate.next({
      sessionId: 's1',
      phase: 'WaitingForAuthorization',
      authorizationUrl: 'https://claude.ai',
      failureReason: null,
      failureMessage: null,
    });
  }

  // Only `detail` matters to the client; ErrorProblemExtensions.ToProblem writes the error message there.
  const codeRejectedProblem = {
    title: 'Bad Request',
    status: 400,
    detail: "That doesn't look like the full code. Copy all of it, including the # in the middle.",
  };

  function rejectCode(service: SettingsService, httpMock: HttpTestingController): void {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    service.submitLoginCode('INVALID-CODE');
    httpMock.expectOne('/api/credentials/login/code').flush(codeRejectedProblem, { status: 400, statusText: 'Bad Request' });
  }

  it('should expose the server detail as codeError when the code is refused with a 400', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    pushWaiting(mockSignalR);

    // Act
    rejectCode(service, httpMock);

    // Assert
    expect(service.codeError()).toBe("That doesn't look like the full code. Copy all of it, including the # in the middle.");
    expect(service.loginPhase()).toBe('WaitingForAuthorization');
    expect(service.codeSubmitting()).toBe(false);
  });

  it('should fall back to the generic codeError when a 422 carries no detail', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    pushWaiting(mockSignalR);
    vi.spyOn(console, 'error').mockImplementation(() => {});

    // Act
    service.submitLoginCode('a-code');
    httpMock.expectOne('/api/credentials/login/code').flush('Unprocessable', { status: 422, statusText: 'Unprocessable Entity' });

    // Assert
    expect(service.codeError()).toBe(SUBMIT_CODE_ERROR);
  });

  it('should fall back to the generic codeError on a network error', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    pushWaiting(mockSignalR);
    vi.spyOn(console, 'error').mockImplementation(() => {});

    // Act
    service.submitLoginCode('a-code');
    httpMock.expectOne('/api/credentials/login/code').error(new ProgressEvent('error'), { status: 0, statusText: '' });

    // Assert
    expect(service.codeError()).toBe(SUBMIT_CODE_ERROR);
  });

  it('should clear codeError as soon as the code is submitted again', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    pushWaiting(mockSignalR);
    rejectCode(service, httpMock);

    // Act
    service.submitLoginCode('INVALID-CODE');

    // Assert
    expect(service.codeError()).toBeNull();
    httpMock.expectOne('/api/credentials/login/code').flush(null);
  });

  it('should clear codeError when cancelLogin is called', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    pushWaiting(mockSignalR);
    rejectCode(service, httpMock);

    // Act
    service.cancelLogin();

    // Assert
    expect(service.codeError()).toBeNull();
  });

  it('should clear codeError when startLogin is called', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    pushWaiting(mockSignalR);
    rejectCode(service, httpMock);

    // Act
    service.startLogin();

    // Assert
    expect(service.codeError()).toBeNull();
    httpMock.expectOne('/api/credentials/login/start').flush({ sessionId: 's2' }, { status: 202, statusText: 'Accepted' });
  });

  it('should clear codeError when SignalR moves the session to Failed', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    pushWaiting(mockSignalR);
    rejectCode(service, httpMock);

    // Act
    mockSignalR.loginSessionUpdate.next({
      sessionId: 's1',
      phase: 'Failed',
      authorizationUrl: null,
      failureReason: 'InvalidCode',
      failureMessage: null,
    });

    // Assert
    expect(service.codeError()).toBeNull();
  });

  // Cycle: cancelLogin clears all login signals
  it('should clear all login phase signals when cancelLogin is called', () => {
    // Arrange
    const { service, httpMock, mockSignalR } = setupWithSignalR();
    mockSignalR.loginSessionUpdate.next({
      sessionId: 's1',
      phase: 'WaitingForAuthorization',
      authorizationUrl: 'https://claude.ai/oauth/authorize?q=1',
      failureReason: null,
      failureMessage: null,
    });
    expect(service.loginPhase()).toBe('WaitingForAuthorization');
    expect(service.loginUrl()).toBe('https://claude.ai/oauth/authorize?q=1');

    // Act
    service.cancelLogin();

    // Assert
    expect(service.loginPhase()).toBeNull();
    expect(service.loginUrl()).toBeNull();
    expect(service.loginError()).toBeNull();
    expect(service.codeSubmitting()).toBe(false);
    httpMock.verify();
  });
});

describe('SettingsService — SignalR re-sync', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  function buildSettingsResponse(overrides: Record<string, unknown> = {}): Record<string, unknown> {
    return {
      maxConcurrent: 3,
      timeoutMinutes: 60,
      usageLimitResetsAt: null,
      isDispatchPaused: false,
      autoResumeOnUsageReset: true,
      imageTag: 'foundry-worker:local',
      buildEnabled: true,
      nestedDockerEnabled: false,
      imageBuildStatus: 'Idle',
      lastImageBuildError: null,
      hasUsableImage: false,
      nextRetryAt: null,
      attempt: 0,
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

  function flushSettings(httpMock: HttpTestingController, settingsOverrides: Record<string, unknown> = {}): void {
    httpMock.expectOne('/api/settings').flush(buildSettingsResponse(settingsOverrides));
    httpMock.expectOne('/api/credentials').flush(buildCredentialsResponse());
  }

  // Cycle: reconnected triggers a GET /api/settings after debounce window
  it('should reload settings when SystemSignalRService.reconnected emits (after debounce)', () => {
    // Arrange
    const mockSignalR = createMockSignalRService();
    const { httpMock } = setupService(mockSignalR);

    // Act
    mockSignalR.reconnected.next();
    vi.advanceTimersByTime(300);

    // Assert — both endpoints fired
    flushSettings(httpMock);
  });

  // Cycle: reloadTrigger triggers a GET /api/settings after debounce window
  it('should reload settings when SystemSignalRService.reloadTrigger emits (after debounce)', () => {
    // Arrange
    const mockSignalR = createMockSignalRService();
    const { httpMock } = setupService(mockSignalR);

    // Act
    mockSignalR.reloadTrigger.next();
    vi.advanceTimersByTime(300);

    // Assert — both endpoints fired
    flushSettings(httpMock);
  });

  // Cycle: image-build reload trigger fires exactly one /api/settings GET
  it('should fire exactly one GET /api/settings when reloadTrigger emits for image-build wiring', () => {
    // Arrange
    const mockSignalR = createMockSignalRService();
    const { service, httpMock } = setupService(mockSignalR);

    // Seed Building via an initial /api/settings fetch
    service.loadSettings();
    flushSettings(httpMock, { imageBuildStatus: 'Building' });
    expect(service.imageBuildStatus()).toBe('Building');

    // Act — image-build SignalR fires reloadTrigger
    mockSignalR.reloadTrigger.next();
    vi.advanceTimersByTime(300);

    // Assert — exactly one reload cycle triggered
    httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ imageBuildStatus: 'Idle' }));
    httpMock.expectOne('/api/credentials').flush(buildCredentialsResponse());

    expect(service.imageBuildStatus()).toBe('Idle');
    httpMock.verify();
  });

  // Cycle: separate emissions (outside debounce window) each trigger a reload
  it('should reload settings each time reconnected emits outside the debounce window', () => {
    // Arrange
    const mockSignalR = createMockSignalRService();
    const { httpMock } = setupService(mockSignalR);

    // Act — first emission + advance past debounce
    mockSignalR.reconnected.next();
    vi.advanceTimersByTime(300);
    flushSettings(httpMock);

    // Second emission + advance past debounce
    mockSignalR.reconnected.next();
    vi.advanceTimersByTime(300);

    // Assert — second GET fires
    flushSettings(httpMock);
  });

  // Cycle: rapid burst of emissions collapses to a single reload (debounce coalescing)
  it('should coalesce a rapid burst of reloadTrigger emissions into a single reload', () => {
    // Arrange
    const mockSignalR = createMockSignalRService();
    const { httpMock } = setupService(mockSignalR);

    // Act — fire three emissions rapidly (within the debounce window)
    mockSignalR.reloadTrigger.next();
    mockSignalR.reloadTrigger.next();
    mockSignalR.reloadTrigger.next();

    // No reload should have fired yet (debounce window not elapsed)
    httpMock.expectNone('/api/settings');
    httpMock.expectNone('/api/credentials');

    // Advance past the debounce window
    vi.advanceTimersByTime(300);

    // Assert — exactly one reload, not three
    flushSettings(httpMock);
  });

  // Cycle: a new trigger cancels the in-flight reload (switchMap)
  it('should cancel the in-flight reload when a new trigger arrives before the previous response completes', () => {
    // Arrange
    const mockSignalR = createMockSignalRService();
    const { httpMock } = setupService(mockSignalR);

    // Act — first emission, advance past debounce, requests are in-flight
    mockSignalR.reconnected.next();
    vi.advanceTimersByTime(300);
    // First batch in-flight — flush them immediately so httpMock is clean
    httpMock.match('/api/settings').forEach(r => r.flush(buildSettingsResponse()));
    httpMock.match('/api/credentials').forEach(r => r.flush(buildCredentialsResponse()));

    // Second emission starts a new one after debounce
    mockSignalR.reconnected.next();
    vi.advanceTimersByTime(300);

    // Assert — second reload fires
    flushSettings(httpMock);
  });
});


describe('SettingsService — retry fields', () => {
  afterEach(() => TestBed.resetTestingModule());

  function setup() {
    const mockSignalR = createMockSignalRService();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        DispatchService,
        { provide: SystemSignalRService, useValue: mockSignalR },
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    return {
      service: TestBed.inject(SettingsService),
      httpMock: TestBed.inject(HttpTestingController),
    };
  }

  function buildSettings(overrides: Record<string, unknown> = {}): Record<string, unknown> {
    return {
      maxConcurrent: 3,
      timeoutMinutes: 60,
      usageLimitResetsAt: null,
      isDispatchPaused: false,
      autoResumeOnUsageReset: true,
      imageTag: 'foundry-worker:local',
      buildEnabled: true,
      nestedDockerEnabled: false,
      imageBuildStatus: 'Idle',
      lastImageBuildError: null,
      hasUsableImage: false,
      nextRetryAt: null,
      attempt: 0,
      ...overrides,
    };
  }

  function buildCredentials(): Record<string, unknown> {
    return {
      accountId: '00000000-0000-0000-0000-000000000001',
      authMode: 'ApiKey',
      oAuthStatus: 'NotConfigured',
      subscriptionType: null,
      oAuthAccountEmail: null,
      oAuthAccountOrgName: null,
    };
  }

  it('should start with null imageBuildNextRetryAt and 0 imageBuildAttempt', () => {
    // Arrange / Act
    const { service, httpMock } = setup();

    // Assert
    expect(service.imageBuildNextRetryAt()).toBeNull();
    expect(service.imageBuildAttempt()).toBe(0);
    httpMock.verify();
  });

  it('should populate imageBuildNextRetryAt and imageBuildAttempt from loadSettings response', () => {
    // Arrange
    const { service, httpMock } = setup();

    // Act
    service.loadSettings();
    httpMock.expectOne('/api/settings').flush(buildSettings({ imageBuildStatus: 'Failed', nextRetryAt: '2026-08-08T12:00:00Z', attempt: 2 }));
    httpMock.expectOne('/api/credentials').flush(buildCredentials());

    // Assert
    expect(service.imageBuildNextRetryAt()).toBe('2026-08-08T12:00:00Z');
    expect(service.imageBuildAttempt()).toBe(2);
    httpMock.verify();
  });

  it('should populate imageBuildNextRetryAt and imageBuildAttempt from updateWorkerImageFlags response', () => {
    // Arrange
    const { service, httpMock } = setup();

    // Act
    service.updateWorkerImageFlags({ imageTag: 'foundry-worker:local', buildEnabled: true });
    httpMock.expectOne('/api/settings/worker-image').flush(buildSettings({ imageBuildStatus: 'Failed', nextRetryAt: '2026-08-08T14:00:00Z', attempt: 1 }));

    // Assert
    expect(service.imageBuildNextRetryAt()).toBe('2026-08-08T14:00:00Z');
    expect(service.imageBuildAttempt()).toBe(1);
    httpMock.verify();
  });

  it('should populate imageBuildNextRetryAt and imageBuildAttempt from retryImageBuild response', () => {
    // Arrange
    const { service, httpMock } = setup();

    // Act
    service.retryImageBuild();
    httpMock.expectOne('/api/settings/worker-image/retry').flush(buildSettings({ imageBuildStatus: 'Building', nextRetryAt: null, attempt: 0 }));

    // Assert — Building clears nextRetryAt
    expect(service.imageBuildNextRetryAt()).toBeNull();
    expect(service.imageBuildAttempt()).toBe(0);
    httpMock.verify();
  });

  it('should clear imageBuildNextRetryAt when loadSettings returns Building after a Failed state with nextRetryAt', () => {
    // Arrange — seed Failed state with a nextRetryAt via loadSettings
    const { service, httpMock } = setup();
    service.loadSettings();
    httpMock.expectOne('/api/settings').flush(buildSettings({ imageBuildStatus: 'Failed', nextRetryAt: '2026-08-08T12:00:00Z', attempt: 3 }));
    httpMock.expectOne('/api/credentials').flush(buildCredentials());
    expect(service.imageBuildNextRetryAt()).toBe('2026-08-08T12:00:00Z');

    // Act — reload with Building (server ignores nextRetryAt when Building)
    service.loadSettings();
    httpMock.expectOne('/api/settings').flush(buildSettings({ imageBuildStatus: 'Building', nextRetryAt: null, attempt: 0 }));
    httpMock.expectOne('/api/credentials').flush(buildCredentials());

    // Assert
    expect(service.imageBuildNextRetryAt()).toBeNull();
    httpMock.verify();
  });

  it('should keep imageBuildNextRetryAt when an Idle response carries a failed scheduled rebuild', () => {
    // Arrange
    const { service, httpMock } = setup();

    // Act
    service.loadSettings();
    httpMock.expectOne('/api/settings').flush(buildSettings({ imageBuildStatus: 'Idle', lastImageBuildError: 'apt failed', nextRetryAt: '2026-11-25T08:00:00Z', attempt: 1 }));
    httpMock.expectOne('/api/credentials').flush(buildCredentials());

    // Assert
    expect(service.imageBuildNextRetryAt()).toBe('2026-11-25T08:00:00Z');
    httpMock.verify();
  });
});

describe('SettingsService — isColdBuildBlocking', () => {
  afterEach(() => TestBed.resetTestingModule());

  function createMockAccountPresenceService() {
    const hasAccountsSignal: WritableSignal<boolean> = signal(false);
    return {
      hasAccounts: hasAccountsSignal.asReadonly() as Signal<boolean>,
      setHasAccounts: (value: boolean) => hasAccountsSignal.set(value),
    };
  }

  function setupWithPresence() {
    const mockSignalR = createMockSignalRService();
    const mockPresence = createMockAccountPresenceService();
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        DispatchService,
        { provide: SystemSignalRService, useValue: mockSignalR },
        { provide: AccountPresenceService, useValue: mockPresence },
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    return {
      service: TestBed.inject(SettingsService),
      httpMock: TestBed.inject(HttpTestingController),
      mockPresence,
      mockSignalR,
    };
  }

  function buildSettingsResponse(overrides: Record<string, unknown> = {}): Record<string, unknown> {
    return {
      maxConcurrent: 3,
      timeoutMinutes: 60,
      usageLimitResetsAt: null,
      isDispatchPaused: false,
      autoResumeOnUsageReset: true,
      imageTag: 'foundry-worker:local',
      buildEnabled: true,
      nestedDockerEnabled: false,
      imageBuildStatus: 'Idle',
      lastImageBuildError: null,
      hasUsableImage: false,
      nextRetryAt: null,
      attempt: 0,
      ...overrides,
    };
  }

  function buildCredentials(): Record<string, unknown> {
    return {
      accountId: '00000000-0000-0000-0000-000000000001',
      authMode: 'ApiKey',
      oAuthStatus: 'NotConfigured',
      subscriptionType: null,
      oAuthAccountEmail: null,
      oAuthAccountOrgName: null,
    };
  }

  // Cycle 1: hasAccounts=true + hasUsableImage=false → isColdBuildBlocking is true
  it('should be true when hasAccounts is true and there is no usable image', () => {
    // Arrange
    const { service, httpMock, mockPresence } = setupWithPresence();
    mockPresence.setHasAccounts(true);
    service.loadSettings();
    httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ hasUsableImage: false }));
    httpMock.expectOne('/api/credentials').flush(buildCredentials());

    // Act
    // (computed signal — no explicit call)

    // Assert
    expect(service.isColdBuildBlocking()).toBe(true);
    httpMock.verify();
  });

  // Cycle 2: hasAccounts=false → isColdBuildBlocking is false regardless of usable image
  it('should be false when hasAccounts is false regardless of usable image', () => {
    // Arrange
    const { service, httpMock, mockPresence } = setupWithPresence();
    mockPresence.setHasAccounts(false);
    service.loadSettings();
    httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ hasUsableImage: false }));
    httpMock.expectOne('/api/credentials').flush(buildCredentials());

    // Act
    // (computed signal — no explicit call)

    // Assert
    expect(service.isColdBuildBlocking()).toBe(false);
    httpMock.verify();
  });

  // Cycle 3: hasAccounts=true + hasUsableImage=true → isColdBuildBlocking is false
  it('should be false when hasAccounts is true but there is a usable image', () => {
    // Arrange
    const { service, httpMock, mockPresence } = setupWithPresence();
    mockPresence.setHasAccounts(true);
    service.loadSettings();
    httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ hasUsableImage: true }));
    httpMock.expectOne('/api/credentials').flush(buildCredentials());

    // Act
    // (computed signal — no explicit call)

    // Assert
    expect(service.isColdBuildBlocking()).toBe(false);
    httpMock.verify();
  });

  // Cycle 4: reactive — flipping hasAccounts live updates isColdBuildBlocking
  it('should react to hasAccounts changing from false to true while hasUsableImage remains false', () => {
    // Arrange
    const { service, httpMock, mockPresence } = setupWithPresence();
    mockPresence.setHasAccounts(false);
    service.loadSettings();
    httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ hasUsableImage: false }));
    httpMock.expectOne('/api/credentials').flush(buildCredentials());
    expect(service.isColdBuildBlocking()).toBe(false);

    // Act
    mockPresence.setHasAccounts(true);

    // Assert
    expect(service.isColdBuildBlocking()).toBe(true);
    httpMock.verify();
  });

  describe('SignalR-triggered reload', () => {
    beforeEach(() => vi.useFakeTimers());
    afterEach(() => vi.useRealTimers());

    // Cycle 5: Building → Idle over SignalR clears isColdBuildBlocking
    it('should transition imageBuildStatus from Building to Idle and clear isColdBuildBlocking when reloadTrigger fires', () => {
      // Arrange
      const { service, httpMock, mockPresence, mockSignalR } = setupWithPresence();
      mockPresence.setHasAccounts(true);

      // Seed Building via an initial /api/settings fetch
      service.loadSettings();
      httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ imageBuildStatus: 'Building', hasUsableImage: false }));
      httpMock.expectOne('/api/credentials').flush(buildCredentials());
      expect(service.imageBuildStatus()).toBe('Building');
      expect(service.isColdBuildBlocking()).toBe(true);

      // Act — image-build SignalR fires reloadTrigger, advance past the 300ms debounce
      mockSignalR.reloadTrigger.next();
      vi.advanceTimersByTime(300);

      // Flush /api/settings returning Idle + hasUsableImage: true
      httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ imageBuildStatus: 'Idle', hasUsableImage: true }));
      httpMock.expectOne('/api/credentials').flush(buildCredentials());

      // Assert — status cleared and cold-build gate lifted
      expect(service.imageBuildStatus()).toBe('Idle');
      expect(service.isColdBuildBlocking()).toBe(false);
      httpMock.verify();
    });
  });
});

describe('SettingsService — worker environment', () => {
  const ENV_URL = '/api/settings/worker-environment';
  const ENV = {
    memoryLimitMb: 4096,
    cpuLimit: 1.5,
    pidsLimit: 256,
  };
  let service: SettingsService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    const setup = setupService();
    service = setup.service;
    httpMock = setup.httpMock;
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should populate workerEnvironment from the loaded settings', async () => {
    // Arrange
    const loading = service.loadSettings();
    flushLoadSettings(httpMock, ENV);
    await loading;

    // Act
    const environment = service.workerEnvironment();

    // Assert
    expect(environment).toEqual(ENV);
  });

  it('should PUT the environment to /api/settings/worker-environment', () => {
    // Arrange / Act
    service.updateWorkerEnvironment(ENV);
    const req = httpMock.expectOne(ENV_URL);
    req.flush(buildSettingsResponse(ENV));

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual(ENV);
  });

  it('should set savingWorkerEnvironment while the PUT is in flight', () => {
    // Arrange / Act
    service.updateWorkerEnvironment(ENV);
    const saving = service.savingWorkerEnvironment();
    httpMock.expectOne(ENV_URL).flush(buildSettingsResponse(ENV));

    // Assert
    expect(saving).toBe(true);
    expect(service.savingWorkerEnvironment()).toBe(false);
  });

  it('should refresh workerEnvironment and flag success after a successful save', () => {
    // Arrange
    service.updateWorkerEnvironment(ENV);

    // Act
    httpMock.expectOne(ENV_URL).flush(buildSettingsResponse({ ...ENV, memoryLimitMb: 8192 }));

    // Assert
    expect(service.workerEnvironment()!.memoryLimitMb).toBe(8192);
    expect(service.saveWorkerEnvironmentSuccess()).toBe(true);
  });

  it('should expose the problem detail and code when the save is rejected', () => {
    // Arrange
    service.updateWorkerEnvironment(ENV);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(ENV_URL).flush(
      { detail: 'CPU limit 64 is not allowed.', type: 'tag:foundry,2026:problems/Settings.InvalidCpuLimit' },
      { status: 400, statusText: 'Bad Request' },
    );

    // Assert
    expect(service.saveWorkerEnvironmentError()).toBe('CPU limit 64 is not allowed.');
    expect(service.saveWorkerEnvironmentErrorCode()).toBe('Settings.InvalidCpuLimit');
    expect(service.saveWorkerEnvironmentSuccess()).toBe(false);
    expect(service.savingWorkerEnvironment()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/worker-environment' }));
  });

  it('should fall back to a fixed message when the error has no problem detail', () => {
    // Arrange
    service.updateWorkerEnvironment(ENV);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(ENV_URL).flush('boom', { status: 500, statusText: 'Server Error' });

    // Assert
    expect(service.saveWorkerEnvironmentError()).toBe('Failed to save worker environment');
    expect(service.saveWorkerEnvironmentErrorCode()).toBeNull();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings/worker-environment' }));
  });
});

describe('SettingsService — claude code settings', () => {
  const CLAUDE_CODE_URL = '/api/settings/claude-code';
  const CLAUDE_CODE = { additionalDenyRules: ['Bash(rm:*)'] };
  let service: SettingsService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    const setup = setupService();
    service = setup.service;
    httpMock = setup.httpMock;
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should populate claudeCodeSettings from the loaded settings', async () => {
    // Arrange
    const loading = service.loadSettings();
    flushLoadSettings(httpMock, CLAUDE_CODE);
    await loading;

    // Act
    const settings = service.claudeCodeSettings();

    // Assert
    expect(settings).toEqual(CLAUDE_CODE);
  });

  it('should PUT the settings to /api/settings/claude-code and refresh claudeCodeSettings on success', () => {
    // Arrange
    service.updateClaudeCodeSettings(CLAUDE_CODE);

    // Act
    const req = httpMock.expectOne(CLAUDE_CODE_URL);
    req.flush(buildSettingsResponse({ ...CLAUDE_CODE, additionalDenyRules: ['Bash(curl:*)'] }));

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual(CLAUDE_CODE);
    expect(req.request.body).not.toHaveProperty('blockCiCdEdits');
    expect(service.claudeCodeSettings()!.additionalDenyRules).toEqual(['Bash(curl:*)']);
    expect(service.saveClaudeCodeSuccess()).toBe(true);
    expect(service.savingClaudeCode()).toBe(false);
  });

  it('should expose the problem detail and code when the save is rejected', () => {
    // Arrange
    service.updateClaudeCodeSettings(CLAUDE_CODE);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(CLAUDE_CODE_URL).flush(
      { detail: 'Deny rule is malformed.', type: 'tag:foundry,2026:problems/Settings.InvalidDenyRule' },
      { status: 400, statusText: 'Bad Request' },
    );

    // Assert
    expect(service.saveClaudeCodeError()).toBe('Deny rule is malformed.');
    expect(service.saveClaudeCodeErrorCode()).toBe('Settings.InvalidDenyRule');
    expect(service.saveClaudeCodeSuccess()).toBe(false);
    expect(service.savingClaudeCode()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/settings/claude-code' }));
  });

  it('should fall back to a fixed message when the error has no problem detail', () => {
    // Arrange
    service.updateClaudeCodeSettings(CLAUDE_CODE);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(CLAUDE_CODE_URL).flush('boom', { status: 500, statusText: 'Server Error' });

    // Assert
    expect(service.saveClaudeCodeError()).toBe('Failed to save Claude Code settings');
    expect(service.saveClaudeCodeErrorCode()).toBeNull();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/settings/claude-code' }));
  });
});

describe('SettingsService — failed loads', () => {
  beforeEach(() => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
  });

  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  function setup() {
    const mockSignalR = createMockSignalRService();
    const hasAccounts: WritableSignal<boolean> = signal(true);
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        DispatchService,
        { provide: SystemSignalRService, useValue: mockSignalR },
        { provide: AccountPresenceService, useValue: { hasAccounts: hasAccounts.asReadonly() } },
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    return {
      service: TestBed.inject(SettingsService),
      httpMock: TestBed.inject(HttpTestingController),
      mockSignalR,
    };
  }

  const credentials = {
    accountId: '00000000-0000-0000-0000-000000000001',
    authMode: 'ApiKey',
    oAuthStatus: 'NotConfigured',
    subscriptionType: null,
    oAuthAccountEmail: null,
    oAuthAccountOrgName: null,
  };

  function flushOk(httpMock: HttpTestingController, hasUsableImage: boolean): void {
    httpMock.expectOne('/api/settings').flush(buildSettingsResponse({ hasUsableImage }));
    httpMock.expectOne('/api/credentials').flush(credentials);
  }

  function failFirstAttempt(httpMock: HttpTestingController, status = 500): void {
    httpMock.expectOne('/api/settings').flush('x', { status, statusText: 'err' });
    httpMock.match('/api/credentials');
    
  }

  it('does not block while no settings response has arrived', () => {
    const { service } = setup();
    expect(service.isColdBuildBlocking()).toBe(false);
  });

  for (const failing of ['/api/settings', '/api/credentials']) {
    it(`does not block and sets the load error when ${failing} fails on the initial load`, async () => {
      const { service, httpMock } = setup();
      const outcome = service.loadSettings();
      httpMock.expectOne(failing).flush('x', { status: 500, statusText: 'err' });
      httpMock.match(failing === '/api/settings' ? '/api/credentials' : '/api/settings');
      

      expect(await outcome).toBe('failed');
      expect(service.isColdBuildBlocking()).toBe(false);
      expect(service.hasUsableImage()).toBeNull();
      expect(service.loadError()).not.toBeNull();
      httpMock.verify();
    });
  }

  it('retries a failed reload after 1 s, 2 s and 4 s then unknowns the image state', () => {
    vi.useFakeTimers();
    const { service, httpMock, mockSignalR } = setup();
    service.loadSettings();
    flushOk(httpMock, false);
    expect(service.isColdBuildBlocking()).toBe(true);

    mockSignalR.reloadTrigger.next();
    vi.advanceTimersByTime(300);
    failFirstAttempt(httpMock);
    vi.advanceTimersByTime(999);
    httpMock.expectNone('/api/settings');
    vi.advanceTimersByTime(1);
    failFirstAttempt(httpMock);
    vi.advanceTimersByTime(2000);
    failFirstAttempt(httpMock);
    vi.advanceTimersByTime(3999);
    httpMock.expectNone('/api/settings');
    vi.advanceTimersByTime(1);
    failFirstAttempt(httpMock);

    expect(service.hasUsableImage()).toBeNull();
    expect(service.isColdBuildBlocking()).toBe(false);
    expect(service.loadError()).not.toBeNull();
    httpMock.verify();
  });

  it('does not retry a 401 and clears the image state', () => {
    vi.useFakeTimers();
    const { service, httpMock, mockSignalR } = setup();
    service.loadSettings();
    flushOk(httpMock, false);

    mockSignalR.reconnected.next();
    vi.advanceTimersByTime(300);
    failFirstAttempt(httpMock, 401);
    vi.advanceTimersByTime(10_000);

    httpMock.expectNone('/api/settings');
    expect(service.hasUsableImage()).toBeNull();
  });

  it('requests settings again when a trigger emits after a failed reload', () => {
    vi.useFakeTimers();
    const { service, httpMock, mockSignalR } = setup();
    mockSignalR.reloadTrigger.next();
    vi.advanceTimersByTime(300);
    failFirstAttempt(httpMock);
    vi.advanceTimersByTime(1000);
    failFirstAttempt(httpMock);
    vi.advanceTimersByTime(2000);
    failFirstAttempt(httpMock);
    vi.advanceTimersByTime(4000);
    failFirstAttempt(httpMock);

    mockSignalR.reconnected.next();
    vi.advanceTimersByTime(300);
    flushOk(httpMock, true);

    expect(service.hasUsableImage()).toBe(true);
    expect(service.loadError()).toBeNull();
  });

  it('clears the login phase without an unhandled error when the reload after Succeeded fails', () => {
    const { service, httpMock, mockSignalR } = setup();
    mockSignalR.loginSessionUpdate.next({ phase: 'Succeeded', authorizationUrl: null, failureReason: null } as LoginSessionUpdate);
    failFirstAttempt(httpMock);

    expect(service.loginPhase()).toBeNull();
  });
});
