import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  InputSignal,
  OutputEmitterRef,
  Signal,
  WritableSignal,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { Location } from '@angular/common';
import { Subscription } from 'rxjs';
import { LogViewComponent } from '../../../shared/components/log-view/log-view';
import { ToolchainListComponent } from '../../../shared/components/toolchain-list/toolchain-list';
import { SafeHrefPipe } from '../../../shared/pipes/safe-href.pipe';
import { IssueDetail } from '../../issues/issue.model';
import { RevertedFilesComponent } from '../../issues/reverted-files/reverted-files';
import { SecretFindingsComponent } from '../../issues/secret-findings/secret-findings';
import { WorkerRunDetail } from '../../workers/worker-run.model';
import { WorkerRunService } from '../../workers/worker-run.service';
import { PaneActivityComponent } from '../pane-activity/pane-activity';
import { PaneClarificationsComponent } from '../pane-clarifications/pane-clarifications';
import { ClarificationRoundView, buildRound } from '../pane-clarifications/pane-clarifications.model';
import { Diagnosis } from '../pane-postmortem/diagnosis.model';
import { DiagnosisService } from '../pane-postmortem/diagnosis.service';
import { PaneReviewComponent } from '../pane-review/pane-review';
import { ContentRow, ImplementContent, failureOf, implementContent, runDetailRows, triageRows } from './run-content.model';
import { RunOutcome, TimelineRunEntry, runAnchorId, runMeta, runOutcome, runTitle } from './timeline.model';

type Loaded<T> =
  | { readonly status: 'idle' }
  | { readonly status: 'loading' }
  | { readonly status: 'loaded'; readonly value: T };

// The diagnosis is stored by an outbox handler after the run ends, so it can trail the run's end.
const DIAGNOSIS_RETRY_INTERVAL_MS = 3_000;
const DIAGNOSIS_RETRY_WINDOW_MS = 60_000;

let nextId = 0;

/**
 * One run on the Timeline: a one-line head that opens in place. Opened, it leads with what its role produced and
 * folds the rest under Run details; while its worker runs it shows the live activity instead, and settles in place
 * when the run ends.
 */
@Component({
  selector: 'fd-timeline-run',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    LogViewComponent,
    PaneActivityComponent,
    PaneClarificationsComponent,
    PaneReviewComponent,
    RevertedFilesComponent,
    SafeHrefPipe,
    SecretFindingsComponent,
    ToolchainListComponent,
  ],
  templateUrl: './timeline-run.html',
  styleUrl: './timeline-run.scss',
})
export class TimelineRunComponent {
  readonly entry: InputSignal<TimelineRunEntry> = input.required<TimelineRunEntry>();
  readonly open: InputSignal<boolean> = input<boolean>(false);
  /** Whether this run's worker is running now. */
  readonly live: InputSignal<boolean> = input<boolean>(false);
  readonly issueId: InputSignal<string> = input.required<string>();
  readonly detail: InputSignal<IssueDetail | null> = input<IssueDetail | null>(null);
  /** Whether this is the issue's newest triage run, the one the issue's verdict and demand belong to. */
  readonly newestTriage: InputSignal<boolean> = input<boolean>(false);
  readonly now: InputSignal<number> = input.required<number>();
  readonly toggled: OutputEmitterRef<void> = output<void>();
  /** A run this entry links to, to open and scroll to in place. */
  readonly revealRun: OutputEmitterRef<string> = output<string>();

  private readonly _id = nextId++;
  protected readonly bodyId = `timeline-run-body-${this._id}`;
  protected readonly findingsHeadingId = `timeline-run-findings-${this._id}`;

  private readonly _workerRunService = inject(WorkerRunService);
  private readonly _diagnosisService = inject(DiagnosisService);
  private readonly _location = inject(Location);

  protected readonly anchorId: Signal<string> = computed(() => runAnchorId(this.entry().workerRunId));
  protected readonly title: Signal<string> = computed(() => runTitle(this.entry()));
  protected readonly providerType: Signal<string> = computed(() => this.detail()?.summary?.providerType ?? '');
  protected readonly outcome: Signal<RunOutcome> = computed(() => {
    const outcome = runOutcome(this.entry());
    const run = this.run();
    if (run === null || run.revertedFiles.length === 0) {
      return outcome;
    }
    // The Timeline entry holds no counts; they come with the loaded run.
    const commits = (run.publishedCommitSubjects ?? []).length;
    const files = run.revertedFiles.length;
    return {
      ...outcome,
      label: `Pushed ${commits} ${commits === 1 ? 'commit' : 'commits'}, ${files} ${files === 1 ? 'file' : 'files'} reverted`,
    };
  });
  protected readonly meta: Signal<readonly string[]> = computed(() => runMeta(this.entry(), this.now()));
  // The page's own path leads the fragment: a bare `#run-…` resolves against `<base href="/">` and leaves the page.
  protected readonly carriedFromHref: Signal<string | null> = computed(() => {
    const from = this.entry().carriedFromRunId;
    return from === null ? null : this._location.prepareExternalUrl(`${this._location.path(false)}#${runAnchorId(from)}`);
  });

  protected revealCarriedFrom(event: MouseEvent): void {
    const from = this.entry().carriedFromRunId;
    if (from === null || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) {
      return;
    }
    event.preventDefault();
    this.revealRun.emit(from);
  }

  private readonly _run: WritableSignal<Loaded<WorkerRunDetail | null>> = signal({ status: 'idle' });
  protected readonly loading: Signal<boolean> = computed(() => this._run().status === 'loading');
  protected readonly run: Signal<WorkerRunDetail | null> = computed(() => {
    const run = this._run();
    return run.status === 'loaded' ? run.value : null;
  });
  protected readonly loadFailed: Signal<boolean> = computed(() => {
    const run = this._run();
    return run.status === 'loaded' && run.value === null;
  });

  protected readonly failure: Signal<ImplementContent['failure']> = computed(() => {
    const run = this.run();
    return run === null ? null : failureOf(run);
  });
  protected readonly implement: Signal<ImplementContent | null> = computed(() => {
    const run = this.run();
    return run === null ? null : implementContent(run);
  });
  protected readonly triage: Signal<readonly ContentRow[]> = computed(() =>
    triageRows(this.run(), this.detail(), this.newestTriage()));
  protected readonly decisions: Signal<readonly ClarificationRoundView[]> = computed(() => {
    const entry = this.entry();
    if (entry.decisions.length === 0) {
      return [];
    }
    const round = { questions: [], input: null, askedAt: entry.createdAt, answeredAt: null, decisions: [...entry.decisions] };
    return [buildRound(round, 1, '', null, this.now())];
  });
  protected readonly details: Signal<readonly ContentRow[]> = computed(() => {
    const run = this.run();
    return run === null ? [] : runDetailRows(run);
  });

  private readonly _diagnosis: WritableSignal<Loaded<Diagnosis | null>> = signal({ status: 'idle' });
  protected readonly diagnosis: Signal<Diagnosis | null> = computed(() => {
    const d = this._diagnosis();
    return d.status === 'loaded' && d.value?.workerRunId === this.entry().workerRunId ? d.value : null;
  });

  private readonly _log: WritableSignal<Loaded<string[] | null>> = signal({ status: 'idle' });
  protected readonly logLines: Signal<string[] | null> = computed(() => {
    const log = this._log();
    return log.status === 'loaded' ? log.value : null;
  });

  // A run's served state or end changing is the only thing that changes what its detail holds.
  private readonly _version: Signal<string> = computed(() => {
    const entry = this.entry();
    return `${entry.workerRunId}|${entry.state}|${entry.endedAt ?? ''}`;
  });

  constructor() {
    let runSub: Subscription | null = null;
    let fetchedVersion: string | null = null;
    effect(() => {
      const open = this.open();
      const version = this._version();
      untracked(() => {
        if (!open || version === fetchedVersion) {
          return;
        }
        fetchedVersion = version;
        runSub?.unsubscribe();
        if (this._run().status === 'idle') {
          this._run.set({ status: 'loading' });
        }
        runSub = this._workerRunService
          .getDetail(this.entry().workerRunId)
          .subscribe((run) => this._run.set({ status: 'loaded', value: run }));
      });
    });

    let diagnosisSub: Subscription | null = null;
    let diagnosisRetry: ReturnType<typeof setTimeout> | null = null;
    const stopDiagnosis = (): void => {
      diagnosisSub?.unsubscribe();
      diagnosisSub = null;
      if (diagnosisRetry !== null) {
        clearTimeout(diagnosisRetry);
        diagnosisRetry = null;
      }
    };
    const loadDiagnosis = (retryUntil: number): void => {
      diagnosisSub = this._diagnosisService.getDiagnosis(this.issueId()).subscribe((lookup) => {
        this._diagnosis.set({ status: 'loaded', value: lookup.kind === 'found' ? lookup.diagnosis : null });
        if (this.diagnosis() === null && Date.now() + DIAGNOSIS_RETRY_INTERVAL_MS <= retryUntil) {
          diagnosisRetry = setTimeout(() => loadDiagnosis(retryUntil), DIAGNOSIS_RETRY_INTERVAL_MS);
        }
      });
    };
    effect(() => {
      const open = this.open();
      const entry = this.entry();
      if (!open || entry.role !== 'postmortem' || entry.endedAt === null) {
        return;
      }
      untracked(() => {
        if (this._diagnosis().status === 'loaded' && this.diagnosis() !== null) {
          return;
        }
        stopDiagnosis();
        loadDiagnosis(Date.now() + DIAGNOSIS_RETRY_WINDOW_MS);
      });
    });

    inject(DestroyRef).onDestroy(() => {
      runSub?.unsubscribe();
      stopDiagnosis();
    });
  }

  protected toggle(): void {
    this.toggled.emit();
  }

  /** The stored log is fetched the first time Run details opens. */
  protected detailsToggled(event: Event): void {
    if (!(event.target as HTMLDetailsElement).open || this._log().status !== 'idle' || !this.entry().hasStoredLog) {
      return;
    }
    this._log.set({ status: 'loading' });
    this._workerRunService
      .getLog(this.entry().workerRunId)
      .subscribe((text) => this._log.set({ status: 'loaded', value: text ? text.split('\n') : [] }));
  }
}
