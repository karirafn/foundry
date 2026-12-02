import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  InputSignal,
  Signal,
  WritableSignal,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { Subscription } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { PaneActivityComponent } from '../pane-activity/pane-activity';
import { Diagnosis } from './diagnosis.model';
import { DiagnosisService } from './diagnosis.service';

// The diagnosis is stored by an outbox handler after the run ends, so it can trail the run's end.
const RETRY_INTERVAL_MS = 3_000;
const RETRY_WINDOW_MS = 60_000;

let nextId = 0;

/**
 * The finished issue's post-mortem: its live activity while it runs, then its stored diagnosis. Renders nothing
 * when neither exists, which covers a post-mortem that failed.
 */
@Component({
  selector: 'fd-pane-postmortem',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [PaneActivityComponent],
  templateUrl: './pane-postmortem.html',
  styleUrl: './pane-postmortem.scss',
})
export class PanePostmortemComponent {
  readonly issueId: InputSignal<string> = input.required<string>();

  protected readonly headingId = `pane-postmortem-heading-${nextId++}`;

  private readonly _workerSignalR = inject(WorkerSignalRService);
  private readonly _diagnosisService = inject(DiagnosisService);

  protected readonly liveRun: Signal<AgentActivity | null> = computed(() => {
    const issueId = this.issueId();
    return this._workerSignalR.roleRuns().find((r) => r.role === 'postmortem' && r.issueId === issueId) ?? null;
  });

  private readonly _diagnosis: WritableSignal<Diagnosis | null> = signal(null);
  protected readonly diagnosis: Signal<Diagnosis | null> = this._diagnosis.asReadonly();

  /** Polite live-region text: set once, when a diagnosis arrives after the run it explains ended. */
  protected readonly announcement: WritableSignal<string> = signal('');

  protected readonly shown: Signal<boolean> = computed(() => this.liveRun() !== null || this.diagnosis() !== null);

  private _fetch: Subscription | null = null;
  private _retry: ReturnType<typeof setTimeout> | null = null;

  constructor() {
    effect(() => {
      const issueId = this.issueId();
      untracked(() => {
        this._stop();
        this._diagnosis.set(null);
        this.announcement.set('');
        this._load(issueId, null);
      });
    });

    let previousRunId: string | null = null;
    effect(() => {
      const runId = this.liveRun()?.workerRunId ?? null;
      if (previousRunId !== null && runId === null) {
        const issueId = untracked(() => this.issueId());
        untracked(() => {
          this._stop();
          this._load(issueId, Date.now() + RETRY_WINDOW_MS);
        });
      }
      previousRunId = runId;
    });

    inject(DestroyRef).onDestroy(() => this._stop());
  }

  /** Loads the diagnosis; with a deadline, a missing one is retried until it arrives or the deadline passes. */
  private _load(issueId: string, retryUntil: number | null): void {
    this._fetch = this._diagnosisService.getDiagnosis(issueId).subscribe((lookup) => {
      if (lookup.kind === 'found') {
        this._diagnosis.set(lookup.diagnosis);
        if (retryUntil !== null) {
          this.announcement.set('Diagnosis ready');
        }
        return;
      }
      if (retryUntil !== null && Date.now() + RETRY_INTERVAL_MS <= retryUntil) {
        this._retry = setTimeout(() => this._load(issueId, retryUntil), RETRY_INTERVAL_MS);
      }
    });
  }

  private _stop(): void {
    this._fetch?.unsubscribe();
    this._fetch = null;
    if (this._retry !== null) {
      clearTimeout(this._retry);
      this._retry = null;
    }
  }
}
