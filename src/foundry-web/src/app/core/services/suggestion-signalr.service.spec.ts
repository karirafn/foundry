import { TestBed } from '@angular/core/testing';
import { SuggestionSignalRService } from './suggestion-signalr.service';
import { HUB_NAMES } from './hub-connection';
import { FakeHubTransport, provideFakeHubs } from '../testing/fake-hub-transport';
import { SuggestionListItem } from '../../features/suggestions/suggestion.model';
import { LastAudit } from '../../features/suggestions/audit-strip/audit-schedule.model';

const ITEM: SuggestionListItem = {
  id: 's-1',
  title: 'Cache the provider rate budget',
  summary: 'Reads hit the provider on every poll.',
  origin: { role: 'retrospective', at: '2026-11-01T00:00:00Z', workerRunId: null, issueNumber: null },
  state: 'open',
  stateReason: 'Raised by the retrospective',
  stateChangedAt: '2026-11-01T00:00:00Z',
  targetRepositoryId: null,
  targetName: 'Foundry',
  type: 'refactor',
  benefit: 4,
  effort: 'M',
  confidence: 'high',
  sightings: 2,
  reRaised: false,
  createdAt: '2026-11-01T00:00:00Z',
  vettingFailure: null,
  stateWorkerRunId: null,
  versions: [],
};

const AUDIT: LastAudit = {
  status: 'running',
  result: 'running',
  workerRunId: 'run-audit',
  startedAt: '2026-12-07T12:12:30Z',
  claimedAt: '2026-12-07T12:20:43Z',
  runStartedAt: '2026-12-07T12:20:50Z',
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

function setup() {
  TestBed.resetTestingModule();
  const hub = new FakeHubTransport();
  TestBed.configureTestingModule({ providers: [provideFakeHubs({ suggestions: hub })] });
  return { svc: TestBed.inject(SuggestionSignalRService), hub };
}

describe('SuggestionSignalRService', () => {
  it('starts the suggestions hub and reports it connected', async () => {
    // Arrange
    const { svc, hub } = setup();

    // Act
    await Promise.resolve();

    // Assert
    expect(hub.startCount).toBe(1);
    expect(svc.connectionStatus()).toBe('connected');
  });

  it('emits the list item of every SuggestionUpdated message', () => {
    // Arrange
    const { svc, hub } = setup();
    const received: SuggestionListItem[] = [];
    svc.updated.subscribe((item) => received.push(item));

    // Act
    hub.emit('SuggestionUpdated', ITEM);

    // Assert
    expect(received).toEqual([ITEM]);
  });

  it('emits the snapshot of every AuditUpdated message', () => {
    // Arrange
    const { svc, hub } = setup();
    const received: LastAudit[] = [];
    svc.auditUpdated.subscribe((audit) => received.push(audit));

    // Act
    hub.emit('AuditUpdated', AUDIT);

    // Assert
    expect(received).toEqual([AUDIT]);
  });

  it('reports reconnecting when the connection drops', async () => {
    // Arrange
    const { svc, hub } = setup();
    await Promise.resolve();

    // Act
    hub.close();

    // Assert
    expect(svc.connectionStatus()).toBe('reconnecting');
  });

  it('is not one of the hubs the connection gate waits on', () => {
    // Assert
    expect(HUB_NAMES).not.toContain('suggestions');
  });
});
