import { Injectable, Signal, WritableSignal, computed, inject, signal } from '@angular/core';
import { Observable, Observer, Subject } from 'rxjs';
import { WorkerActivity } from '../models/worker-activity.model';
import { AgentActivity, AgentActivityEnded } from '../models/agent-activity.model';
import { LoadOutcome } from '../models/load-outcome';
import { ConnectionStatus, HubConnections, SharedHubConnection } from './hub-connection';

/** The workers hub method that returns the current activity of every active run. */
export const GET_CURRENT_ACTIVITY = 'GetCurrentActivity';

/** What `GetCurrentActivity` returns. */
export interface CurrentWorkerActivity {
  readonly workerActivities: readonly WorkerActivity[];
  readonly agentActivities: readonly AgentActivity[];
}

/** Live messages that arrive while the current activity is loading; they may be newer than it. */
interface ArrivedDuringLoad {
  readonly agentActivities: Map<string, AgentActivity>;
  readonly endedRunIds: Set<string>;
}

/** The Worker Roles that improve Foundry; their runs have no lifecycle row of their own. */
export const IMPROVEMENT_ROLES: ReadonlySet<string> = new Set(['postmortem', 'retrospective']);

function isImprovementRole(role: string | null): boolean {
  return role !== null && IMPROVEMENT_ROLES.has(role);
}

// A run that has logged nothing yet counts from its claim.
function eventTime(activity: AgentActivity): number {
  return Date.parse(activity.lastEventAt ?? activity.createdAt);
}

@Injectable({ providedIn: 'root' })
export class WorkerSignalRService {
  private readonly _hub: SharedHubConnection = inject(HubConnections).get('workers');

  private readonly _workerActivitySignal: WritableSignal<WorkerActivity | null> = signal(null);
  readonly workerActivity: Signal<WorkerActivity | null> = this._workerActivitySignal.asReadonly();

  // Signal-backed maps so reads are reactive under OnPush.
  // Wrapping the entire map in a signal means any write causes a new reference,
  // which propagates to all computed/template reads that depend on it.
  private readonly _activityByRunIdSignal: WritableSignal<ReadonlyMap<string, string>> = signal(new Map());
  private readonly _activityByIssueIdSignal: WritableSignal<ReadonlyMap<string, string>> = signal(new Map());

  // Keyed by run: a run with no issue (an audit) has no other key, and two runs never share one.
  private readonly _agentActivityByRunIdSignal: WritableSignal<ReadonlyMap<string, AgentActivity>> = signal(new Map());

  /** Every live Agent Activity projection, one per run holding a slot (from its claim), in arrival order. */
  readonly agentActivities: Signal<readonly AgentActivity[]> = computed(() => [...this._agentActivityByRunIdSignal().values()]);

  /** Number of runs holding a slot, from their claim — the "agents working" count. */
  readonly activeAgentCount: Signal<number> = computed(() => this._agentActivityByRunIdSignal().size);

  /** The live runs of the improvement roles (post-mortems and audits), in arrival order; the pane and audit strip read them, the board does not. */
  readonly roleRuns: Signal<readonly AgentActivity[]> = computed(() =>
    this.agentActivities().filter((a) => isImprovementRole(a.role)));

  readonly connectionStatus: Signal<ConnectionStatus> = this._hub.status;

  private _activityLoad: Promise<LoadOutcome> | null = null;
  private _arrivedDuringLoad: ArrivedDuringLoad | null = null;

  private readonly _reconnected = new Subject<void>();
  readonly reconnected: Observable<void> = this._reconnected.asObservable();

  constructor() {
    this._hub.on<WorkerActivity>('WorkerActivity', (activity) => {
      this._workerActivitySignal.set(activity);

      const nextByRunId = new Map(this._activityByRunIdSignal());
      nextByRunId.set(activity.workerRunId, activity.lastActivityAt);
      this._activityByRunIdSignal.set(nextByRunId);

      const nextByIssueId = new Map(this._activityByIssueIdSignal());
      nextByIssueId.set(activity.issueId, activity.lastActivityAt);
      this._activityByIssueIdSignal.set(nextByIssueId);
    });

    this._hub.on<AgentActivity>('AgentActivity', (activity) => {
      this._arrivedDuringLoad?.agentActivities.set(activity.workerRunId, activity);
      const next = new Map(this._agentActivityByRunIdSignal());
      next.set(activity.workerRunId, activity);
      this._agentActivityByRunIdSignal.set(next);
    });

    this._hub.on<AgentActivityEnded>('AgentActivityEnded', (ended) => {
      this._arrivedDuringLoad?.endedRunIds.add(ended.workerRunId);
      const current = this._agentActivityByRunIdSignal();
      if (!current.has(ended.workerRunId)) {
        return;
      }
      const next = new Map(current);
      next.delete(ended.workerRunId);
      this._agentActivityByRunIdSignal.set(next);
    });

    // Events may have been missed while disconnected, so every connect replaces the state.
    this._hub.onConnected(() => {
      void this.loadActivity();
      this._reconnected.next();
    });

    this._hub.start().then(
      () => void this.loadActivity(),
      () => console.warn('[WorkerSignalRService] Failed to connect to /hubs/workers'),
    );
  }

  /**
   * Replaces the held activity with the hub's current activity, so a run that ended while disconnected
   * is dropped. A load already in flight is shared rather than repeated.
   */
  loadActivity(): Promise<LoadOutcome> {
    this._activityLoad ??= this._fetchActivity().finally(() => {
      this._activityLoad = null;
    });
    return this._activityLoad;
  }

  activityFor(workerRunId: string): string | null {
    return this._activityByRunIdSignal().get(workerRunId) ?? null;
  }

  activityForIssue(issueId: string): string | null {
    return this._activityByIssueIdSignal().get(issueId) ?? null;
  }

  /**
   * Returns the live Agent Activity projection for the issue's active worker run, or null if none has arrived.
   * A post-mortem of the issue is not its worker, so it is left out; read it by run instead. When an ended run's
   * end was missed, the run with the latest event wins.
   */
  agentActivityForIssue(issueId: string): AgentActivity | null {
    let found: AgentActivity | null = null;
    for (const activity of this._agentActivityByRunIdSignal().values()) {
      if (activity.issueId === issueId && !isImprovementRole(activity.role)
        && (found === null || eventTime(activity) >= eventTime(found))) {
        found = activity;
      }
    }
    return found;
  }

  /** Returns the live Agent Activity projection for the run, or null if none has arrived or it ended. */
  agentActivityForRun(workerRunId: string): AgentActivity | null {
    return this._agentActivityByRunIdSignal().get(workerRunId) ?? null;
  }

  private async _fetchActivity(): Promise<LoadOutcome> {
    const arrived: ArrivedDuringLoad = { agentActivities: new Map(), endedRunIds: new Set() };
    this._arrivedDuringLoad = arrived;
    try {
      const current = await this._hub.invoke<CurrentWorkerActivity>(GET_CURRENT_ACTIVITY);
      this._applyCurrent(current, arrived);
      return 'loaded';
    } catch (error: unknown) {
      console.warn('[WorkerSignalRService] Failed to load the current activity', error);
      return 'failed';
    } finally {
      this._arrivedDuringLoad = null;
    }
  }

  private _applyCurrent(current: CurrentWorkerActivity, arrived: ArrivedDuringLoad): void {
    this._activityByRunIdSignal.set(new Map(current.workerActivities.map((a) => [a.workerRunId, a.lastActivityAt])));
    this._activityByIssueIdSignal.set(new Map(current.workerActivities.map((a) => [a.issueId, a.lastActivityAt])));

    const next = new Map(current.agentActivities.map((a) => [a.workerRunId, a]));
    // A message that arrived during the load may be newer than the snapshot.
    for (const [runId, activity] of arrived.agentActivities) {
      const loaded = next.get(runId);
      if (loaded === undefined || eventTime(activity) >= eventTime(loaded)) {
        next.set(runId, activity);
      }
    }
    for (const runId of arrived.endedRunIds) {
      next.delete(runId);
    }
    this._agentActivityByRunIdSignal.set(next);
  }

  streamLog(workerRunId: string): Observable<string> {
    return new Observable((observer: Observer<string>) => {
      const subscription = this._hub.stream<string>('StreamLog', workerRunId).subscribe({
        next: (line: string) => observer.next(line),
        error: (err: unknown) => observer.error(err),
        complete: () => observer.complete(),
      });

      return () => subscription.dispose();
    });
  }
}
