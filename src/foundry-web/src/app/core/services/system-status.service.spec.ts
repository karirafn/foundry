import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { Subject } from 'rxjs';
import { vi } from 'vitest';
import { SystemStatusService } from './system-status.service';
import { SystemSignalRService } from './system-signalr.service';
import { SystemStatusResponse } from '../models/system-status.model';

const NO_EXPIRY = { expiringTokenAccountCount: 0, expiredTokenAccountCount: 0, accountTokenExpiryMessage: null };
const NO_BACKUP_WARNING = { databaseBackupMessage: null, deadLetterCount: 0, deadLetterMessage: null };

function createMockSignalRService() {
  const reconnected$ = new Subject<void>();
  return {
    reconnected: reconnected$.asObservable(),
    applyDockerAvailability: vi.fn(),
    applyAccountTokenStatus: vi.fn(),
    applyAccountTokenExpiryStatus: vi.fn(),
    applyDatabaseBackupStatus: vi.fn(),
    applyDeadLetterStatus: vi.fn(),
    notifications: signal([]).asReadonly(),
    _reconnected$: reconnected$,
  };
}

function setup() {
  const mockSignalR = createMockSignalRService();

  TestBed.configureTestingModule({
    providers: [
      SystemStatusService,
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: SystemSignalRService, useValue: mockSignalR },
    ],
  });

  const svc = TestBed.inject(SystemStatusService);
  const http = TestBed.inject(HttpTestingController);

  return { svc, http, mockSignalR };
}

describe('SystemStatusService', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
  });

  // Cycle 1: on construction, seeds via GET /api/system/status
  it('should call applyDockerAvailability(true) when GET returns dockerAvailable: true', () => {
    // Arrange
    const { http, mockSignalR } = setup();
    const response: SystemStatusResponse = { dockerAvailable: true, invalidTokenAccountCount: 0, accountTokenMessage: null, ...NO_EXPIRY, ...NO_BACKUP_WARNING };

    // Act
    const req = http.expectOne('/api/system/status');
    req.flush(response);

    // Assert
    expect(mockSignalR.applyDockerAvailability).toHaveBeenCalledWith(true);
  });

  // Cycle 2: on construction, seeds with false when Docker is unavailable
  it('should call applyDockerAvailability(false) when GET returns dockerAvailable: false', () => {
    // Arrange
    const { http, mockSignalR } = setup();
    const response: SystemStatusResponse = { dockerAvailable: false, invalidTokenAccountCount: 0, accountTokenMessage: null, ...NO_EXPIRY, ...NO_BACKUP_WARNING };

    // Act
    const req = http.expectOne('/api/system/status');
    req.flush(response);

    // Assert
    expect(mockSignalR.applyDockerAvailability).toHaveBeenCalledWith(false);
  });

  // Cycle 3: HTTP error is swallowed — does not call applyDockerAvailability
  it('should swallow HTTP errors and not call applyDockerAvailability', () => {
    // Arrange
    const { http, mockSignalR } = setup();
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    const req = http.expectOne('/api/system/status');
    req.flush('Server error', { status: 500, statusText: 'Internal Server Error' });

    // Assert
    expect(mockSignalR.applyDockerAvailability).not.toHaveBeenCalled();
    expect(consoleError).toHaveBeenCalledWith(
      '[SystemStatusService] Failed to fetch system status',
      expect.objectContaining({ status: 500 }),
    );
  });

  // Cycle 4: reconnect triggers a new GET and re-seeds
  it('should re-seed from GET /api/system/status when SignalR reconnects', () => {
    // Arrange
    const { http, mockSignalR } = setup();
    const initReq = http.expectOne('/api/system/status');
    initReq.flush({ dockerAvailable: true, invalidTokenAccountCount: 0, accountTokenMessage: null, ...NO_EXPIRY });

    // Act — trigger reconnect
    mockSignalR._reconnected$.next();

    const reconnectReq = http.expectOne('/api/system/status');
    reconnectReq.flush({ dockerAvailable: false, invalidTokenAccountCount: 0, accountTokenMessage: null, ...NO_EXPIRY });

    // Assert
    expect(mockSignalR.applyDockerAvailability).toHaveBeenCalledTimes(2);
    expect(mockSignalR.applyDockerAvailability).toHaveBeenNthCalledWith(1, true);
    expect(mockSignalR.applyDockerAvailability).toHaveBeenNthCalledWith(2, false);
  });

  // Cycle 5: reconnect resurrection guard — reconnect after recovery clears previously-seeded banner
  it('should clear the docker banner when reconnect reveals Docker has recovered', () => {
    // Arrange
    const { http, mockSignalR } = setup();

    // Initial seed: Docker is down
    const initReq = http.expectOne('/api/system/status');
    initReq.flush({ dockerAvailable: false, invalidTokenAccountCount: 0, accountTokenMessage: null, ...NO_EXPIRY });
    expect(mockSignalR.applyDockerAvailability).toHaveBeenLastCalledWith(false);

    // Act — reconnect, Docker now available
    mockSignalR._reconnected$.next();
    const reconnectReq = http.expectOne('/api/system/status');
    reconnectReq.flush({ dockerAvailable: true, invalidTokenAccountCount: 0, accountTokenMessage: null, ...NO_EXPIRY });

    // Assert — true passed (clear the banner)
    expect(mockSignalR.applyDockerAvailability).toHaveBeenLastCalledWith(true);
  });

  describe('account-token seed', () => {
    it('should seed the account-token banner from accountTokenMessage', () => {
      // Arrange
      const { http, mockSignalR } = setup();
      const message = '2 accounts have invalid tokens — enter new ones to resume monitoring.';
      const response: SystemStatusResponse = {
        dockerAvailable: true,
        invalidTokenAccountCount: 2,
        accountTokenMessage: message,
        ...NO_EXPIRY,
        ...NO_BACKUP_WARNING,
      };

      // Act
      http.expectOne('/api/system/status').flush(response);

      // Assert
      expect(mockSignalR.applyAccountTokenStatus).toHaveBeenCalledWith(message);
    });

    it('should clear the account-token banner when accountTokenMessage is null', () => {
      // Arrange
      const { http, mockSignalR } = setup();

      // Act
      http.expectOne('/api/system/status').flush({
        dockerAvailable: true,
        invalidTokenAccountCount: 0,
        accountTokenMessage: null,
        ...NO_EXPIRY,
      });

      // Assert
      expect(mockSignalR.applyAccountTokenStatus).toHaveBeenCalledWith(null);
    });

    it('should treat a missing accountTokenMessage as null', () => {
      // Arrange
      const { http, mockSignalR } = setup();

      // Act
      http.expectOne('/api/system/status').flush({ dockerAvailable: true });

      // Assert
      expect(mockSignalR.applyAccountTokenStatus).toHaveBeenCalledWith(null);
    });
  });

  describe('account-token-expiry seed', () => {
    const EXPIRING = '1 account has a token expiring within 14 days — enter a new one before monitoring stops.';
    const WITH_EXPIRING: SystemStatusResponse = {
      dockerAvailable: true,
      invalidTokenAccountCount: 0,
      accountTokenMessage: null,
      expiringTokenAccountCount: 1,
      expiredTokenAccountCount: 0,
      accountTokenExpiryMessage: EXPIRING,
      databaseBackupMessage: null,
      deadLetterCount: 0,
      deadLetterMessage: null,
    };

    it('should seed the expiry banner from accountTokenExpiryMessage on page load', () => {
      // Arrange
      const { http, mockSignalR } = setup();

      // Act
      http.expectOne('/api/system/status').flush(WITH_EXPIRING);

      // Assert
      expect(mockSignalR.applyAccountTokenExpiryStatus).toHaveBeenCalledWith(EXPIRING);
    });

    it('should re-seed the expiry banner when SignalR reconnects', () => {
      // Arrange
      const { http, mockSignalR } = setup();
      http.expectOne('/api/system/status').flush(WITH_EXPIRING);

      // Act
      mockSignalR._reconnected$.next();
      http
        .expectOne('/api/system/status')
        .flush({ dockerAvailable: true, invalidTokenAccountCount: 0, accountTokenMessage: null, ...NO_EXPIRY });

      // Assert
      expect(mockSignalR.applyAccountTokenExpiryStatus).toHaveBeenNthCalledWith(1, EXPIRING);
      expect(mockSignalR.applyAccountTokenExpiryStatus).toHaveBeenNthCalledWith(2, null);
    });

    it('should treat a missing accountTokenExpiryMessage as null', () => {
      // Arrange
      const { http, mockSignalR } = setup();

      // Act
      http.expectOne('/api/system/status').flush({ dockerAvailable: true });

      // Assert
      expect(mockSignalR.applyAccountTokenExpiryStatus).toHaveBeenCalledWith(null);
    });
  });

  describe('database backup banner', () => {
    const FAILED = 'The last database backup failed. Foundry tries again every hour; the log has the cause.';

    it('should seed the database backup banner from databaseBackupMessage on page load', () => {
      // Arrange
      const { http, mockSignalR } = setup();

      // Act
      http.expectOne('/api/system/status').flush({
        dockerAvailable: true,
        invalidTokenAccountCount: 0,
        accountTokenMessage: null,
        ...NO_EXPIRY,
        databaseBackupMessage: FAILED,
      });

      // Assert
      expect(mockSignalR.applyDatabaseBackupStatus).toHaveBeenCalledWith(FAILED);
    });

    it('should treat a missing databaseBackupMessage as null', () => {
      // Arrange
      const { http, mockSignalR } = setup();

      // Act
      http.expectOne('/api/system/status').flush({ dockerAvailable: true });

      // Assert
      expect(mockSignalR.applyDatabaseBackupStatus).toHaveBeenCalledWith(null);
    });
  });

  describe('dead-letters banner', () => {
    const THREE = '3 internal events could not be delivered: IssueDetected (3).';

    it('should seed the dead-letters banner from deadLetterMessage on page load', () => {
      // Arrange
      const { http, mockSignalR } = setup();

      // Act
      http.expectOne('/api/system/status').flush({
        dockerAvailable: true,
        invalidTokenAccountCount: 0,
        accountTokenMessage: null,
        ...NO_EXPIRY,
        databaseBackupMessage: null,
        deadLetterCount: 3,
        deadLetterMessage: THREE,
      });

      // Assert
      expect(mockSignalR.applyDeadLetterStatus).toHaveBeenCalledWith(THREE);
    });

    it('should treat a missing deadLetterMessage as null', () => {
      // Arrange
      const { http, mockSignalR } = setup();

      // Act
      http.expectOne('/api/system/status').flush({ dockerAvailable: true });

      // Assert
      expect(mockSignalR.applyDeadLetterStatus).toHaveBeenCalledWith(null);
    });

    it('should answer refresh with the status and seed the banners from it', () => {
      // Arrange
      const { svc, http, mockSignalR } = setup();
      http.expectOne('/api/system/status').flush({ dockerAvailable: true, ...NO_EXPIRY, ...NO_BACKUP_WARNING });
      let count: number | undefined;

      // Act
      svc.refresh().subscribe((response) => (count = response.deadLetterCount));
      http.expectOne('/api/system/status').flush({
        dockerAvailable: true,
        invalidTokenAccountCount: 0,
        accountTokenMessage: null,
        ...NO_EXPIRY,
        databaseBackupMessage: null,
        deadLetterCount: 3,
        deadLetterMessage: THREE,
      });

      // Assert
      expect(count).toBe(3);
      expect(mockSignalR.applyDeadLetterStatus).toHaveBeenLastCalledWith(THREE);
    });

    it('should pass a failed refresh to its caller', () => {
      // Arrange
      const { svc, http } = setup();
      http.expectOne('/api/system/status').flush({ dockerAvailable: true, ...NO_EXPIRY, ...NO_BACKUP_WARNING });
      let failed = false;

      // Act
      svc.refresh().subscribe({ error: () => (failed = true) });
      http.expectOne('/api/system/status').flush('boom', { status: 500, statusText: 'Server Error' });

      // Assert
      expect(failed).toBe(true);
    });
  });
});
