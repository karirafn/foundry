import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { FakeHubTransport, provideFakeHubs } from '../testing/fake-hub-transport';
import type {
  LastAudit,
  RetrospectiveSchedule,
} from '../../features/suggestions/audit-strip/audit-schedule.model';
import { AuditStatusService } from './audit-status.service';
import { HubConnections } from './hub-connection';

const SCHEDULE_URL = '/api/retrospective/schedule';

const REQUESTED: LastAudit = {
  status: 'requested',
  result: 'running',
  workerRunId: null,
  startedAt: '2026-12-07T12:12:30Z',
  claimedAt: null,
  runStartedAt: null,
  endedAt: null,
  sourceHost: 'github.com',
  sourceUnavailableReason: null,
  failureCategory: null,
  counts: null,
  summary: null,
  friction: [],
  failedDuring: null,
  failureReason: null,
};

const CLAIMED: LastAudit = {
  ...REQUESTED,
  status: 'claimed',
  workerRunId: 'run-audit',
  claimedAt: '2026-12-07T12:20:43Z',
};

function schedule(lastAudit: LastAudit | null): RetrospectiveSchedule {
  return {
    lastAuditAt: lastAudit?.startedAt ?? null,
    running: lastAudit !== null,
    nextDueAt: null,
    issuesFinishedSince: 3,
    waitingForQuietQueue: false,
    lastAudit,
  };
}

function setup() {
  TestBed.resetTestingModule();
  const hub = new FakeHubTransport();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideFakeHubs({ suggestions: hub })],
  });
  const service = TestBed.inject(AuditStatusService);
  const http = TestBed.inject(HttpTestingController);
  return { service, http, hub };
}

describe('AuditStatusService', () => {
  it('holds the loaded schedule and its last audit', () => {
    // Arrange
    const { service, http } = setup();

    // Act
    http.expectOne(SCHEDULE_URL).flush(schedule(REQUESTED));

    // Assert
    expect(service.schedule()?.issuesFinishedSince).toBe(3);
    expect(service.lastAudit()?.status).toBe('requested');
  });

  it('holds nothing while the schedule fails to load', () => {
    // Arrange
    const { service, http } = setup();
    vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    http.expectOne(SCHEDULE_URL).flush('boom', { status: 500, statusText: 'Server Error' });

    // Assert
    expect(service.schedule()).toBeNull();
    expect(service.lastAudit()).toBeNull();
  });

  it('replaces the last audit with each AuditUpdated snapshot', () => {
    // Arrange
    const { service, http, hub } = setup();
    http.expectOne(SCHEDULE_URL).flush(schedule(REQUESTED));

    // Act
    hub.emit('AuditUpdated', CLAIMED);

    // Assert
    expect(service.lastAudit()?.status).toBe('claimed');
    expect(service.schedule()?.lastAudit?.claimedAt).toBe(CLAIMED.claimedAt);
  });

  it('reloads the schedule when a pushed audit changes status, so when the next audit is due follows it', () => {
    // Arrange
    const { service, http, hub } = setup();
    http.expectOne(SCHEDULE_URL).flush(schedule(REQUESTED));
    const completed: LastAudit = { ...CLAIMED, status: 'completed', result: 'completed', endedAt: '2026-12-07T12:21:30Z' };

    // Act
    hub.emit('AuditUpdated', completed);
    http.expectOne(SCHEDULE_URL).flush({
      ...schedule(completed),
      running: false,
      nextDueAt: '2026-12-14T12:12:30Z',
      waitingForQuietQueue: true,
    });

    // Assert
    expect(service.schedule()?.nextDueAt).toBe('2026-12-14T12:12:30Z');
    expect(service.schedule()?.waitingForQuietQueue).toBe(true);
    expect(service.schedule()?.running).toBe(false);
    http.verify();
  });

  it('does not reload the schedule for a push that keeps the status', () => {
    // Arrange
    const { service, http, hub } = setup();
    http.expectOne(SCHEDULE_URL).flush(schedule(CLAIMED));

    // Act
    hub.emit('AuditUpdated', { ...CLAIMED, sourceHost: 'gitlab.com' });

    // Assert
    expect(service.lastAudit()?.sourceHost).toBe('gitlab.com');
    http.expectNone(SCHEDULE_URL);
  });

  it('holds a pushed audit even when the schedule never loaded', () => {
    // Arrange
    const { service, http, hub } = setup();
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    http.expectOne(SCHEDULE_URL).flush('boom', { status: 500, statusText: 'Server Error' });

    // Act
    hub.emit('AuditUpdated', CLAIMED);

    // Assert
    expect(service.lastAudit()?.workerRunId).toBe('run-audit');
  });

  it('reloads the schedule after the suggestions hub reconnects', async () => {
    // Arrange
    const { service, http, hub } = setup();
    http.expectOne(SCHEDULE_URL).flush(schedule(REQUESTED));
    await Promise.resolve();
    hub.close();

    // Act
    TestBed.inject(HubConnections).get('suggestions').tryNow();
    await Promise.resolve();
    await Promise.resolve();
    http.expectOne(SCHEDULE_URL).flush(schedule(CLAIMED));

    // Assert
    expect(service.lastAudit()?.status).toBe('claimed');
    http.verify();
  });
});
