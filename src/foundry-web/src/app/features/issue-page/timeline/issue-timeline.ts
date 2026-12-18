import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  InputSignal,
  Signal,
  WritableSignal,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { DatePipe } from '@angular/common';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { Subscription } from 'rxjs';
import { Clarification, IssueDetail } from '../../issues/issue.model';
import { PaneClarificationsComponent } from '../pane-clarifications/pane-clarifications';
import { ClarificationRoundView, buildClarifications, buildRound } from '../pane-clarifications/pane-clarifications.model';
import { TimelineRunComponent } from './timeline-run';
import {
  IssueTimeline,
  SPINE_LABELS,
  SpineTone,
  StepsLine,
  TimelinePersonEntry,
  TimelineRound,
  TimelineRunEntry,
  personTitle,
  roundCause,
  roundStats,
  roundTitle,
  runAnchorId,
  runIdFromFragment,
  spineTone,
  stepsDuration,
  stepsLine,
  timelineRuns,
} from './timeline.model';
import { TimelineService } from './timeline.service';

const CLOCK_TICK_MS = 15_000;

let nextId = 0;

type EntryView =
  | {
    readonly kind: 'run';
    readonly key: string;
    readonly tone: SpineTone;
    readonly entry: TimelineRunEntry;
    readonly live: boolean;
    readonly holder: string;
  }
  | {
    readonly kind: 'steps';
    readonly key: string;
    readonly tone: SpineTone;
    readonly line: StepsLine;
    readonly duration: string;
    readonly holder: string;
  }
  | {
    readonly kind: 'person';
    readonly key: string;
    readonly tone: SpineTone;
    readonly title: string;
    readonly at: string;
    readonly rounds: readonly ClarificationRoundView[];
  };

interface LastClarification {
  readonly issueId: string;
  readonly key: string;
  readonly announcement: string;
}

interface RoundView {
  readonly key: string;
  readonly round: TimelineRound;
  readonly title: string;
  readonly cause: string;
  readonly stats: readonly string[];
  readonly expanded: boolean;
  /** Set on the first unrecorded round: the seam the pre-log note sits above. */
  readonly seam: boolean;
  readonly entries: readonly EntryView[];
}

function roundKey(round: TimelineRound): string {
  return `${round.number ?? 'unrecorded'}-${round.startedAt}`;
}

/**
 * The issue's Timeline (ADR 0121: the server composes it, this renders it): rounds newest first, the current one
 * expanded and earlier ones folded to a line; in each, its entries oldest first on a spine coloured by who held the
 * issue. Only the focus run, or the run a `#run-<id>` fragment names, opens on load.
 */
@Component({
  selector: 'fd-issue-timeline',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, PaneClarificationsComponent, TimelineRunComponent],
  templateUrl: './issue-timeline.html',
  styleUrl: './issue-timeline.scss',
})
export class IssueTimelineComponent {
  readonly issueId: InputSignal<string> = input.required<string>();
  /** The page's detail; each new load of it refetches the Timeline. Null while it loads. */
  readonly detail: InputSignal<IssueDetail | null> = input.required<IssueDetail | null>();
  /** Whether a worker runs for the issue now, which makes its open run live. */
  readonly working: InputSignal<boolean> = input<boolean>(false);
  readonly providerType: InputSignal<string> = input<string>('');
  /** The loaded Timeline, or null while it loads or after the issue changes; the side column's Spend reads it. */
  readonly timelineChange = output<IssueTimeline | null>();

  protected readonly headingId = `issue-timeline-heading-${nextId++}`;
  protected readonly legend: readonly { readonly tone: SpineTone; readonly label: string }[] = (
    ['claude', 'code', 'waiting', 'you'] as const
  ).map((tone) => ({ tone, label: SPINE_LABELS[tone] }));

  private readonly _service = inject(TimelineService);
  private readonly _host: HTMLElement = inject(ElementRef<HTMLElement>).nativeElement;
  private readonly _injector = inject(Injector);
  private readonly _fragment: Signal<string | null> = toSignal(inject(ActivatedRoute).fragment, { initialValue: null });

  private readonly _timeline: WritableSignal<IssueTimeline | null> = signal(null);
  protected readonly timeline: Signal<IssueTimeline | null> = this._timeline.asReadonly();
  private readonly _failed: WritableSignal<boolean> = signal(false);
  protected readonly failed: Signal<boolean> = this._failed.asReadonly();

  private readonly _openRuns: WritableSignal<ReadonlySet<string>> = signal(new Set<string>());
  private readonly _toggledRounds: WritableSignal<ReadonlySet<string>> = signal(new Set<string>());

  private readonly _now: WritableSignal<number> = signal(Date.now());
  protected readonly now: Signal<number> = this._now.asReadonly();

  /**
   * The current round's running run: while a worker runs in a working state, or a post-mortem, which runs after the
   * issue has completed and so outside any working state.
   */
  private readonly _liveRunId: Signal<string | null> = computed(() => {
    const timeline = this._timeline();
    if (timeline === null) {
      return null;
    }
    const working = this.working();
    const current = timeline.rounds.find((r) => r.current);
    const running = current?.entries.filter((e): e is TimelineRunEntry =>
      e.kind === 'run' && e.endedAt === null && (working || e.role === 'postmortem')) ?? [];
    return running.length > 0 ? running[running.length - 1].workerRunId : null;
  });

  private readonly _newestTriageId: Signal<string | null> = computed(() => {
    const timeline = this._timeline();
    if (timeline === null) {
      return null;
    }
    const triage = timelineRuns(timeline)
      .filter((r) => r.role === 'triage')
      .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt));
    return triage.length > 0 ? triage[0].workerRunId : null;
  });

  protected readonly newestTriageId: Signal<string | null> = this._newestTriageId;

  protected readonly rounds: Signal<readonly RoundView[]> = computed(() => {
    const timeline = this._timeline();
    if (timeline === null) {
      return [];
    }
    const now = this._now();
    const toggled = this._toggledRounds();
    const liveRunId = this._liveRunId();
    const openByDefault = defaultRoundKey(timeline);
    let seamPlaced = false;
    let questionNumber = 0;
    // Question rounds are numbered oldest first, as the clarification log numbers them.
    const questionNumbers = new Map<TimelinePersonEntry, number>();
    [...timeline.rounds].reverse().forEach((r) => r.entries.forEach((e) => {
      if (e.kind === 'person' && e.action === 'question') {
        questionNumbers.set(e, ++questionNumber);
      }
    }));
    return timeline.rounds.map((round) => {
      const key = roundKey(round);
      const seam = timeline.recordedSince !== null && round.unrecorded && !seamPlaced;
      seamPlaced ||= seam;
      return {
        key,
        round,
        title: roundTitle(round),
        cause: roundCause(round),
        stats: roundStats(round, now),
        expanded: (key === openByDefault) !== toggled.has(key),
        seam,
        entries: round.entries.map((entry, index): EntryView => {
          const tone = spineTone(entry);
          switch (entry.kind) {
            case 'run':
              return {
                kind: 'run',
                key: entry.workerRunId,
                tone,
                entry,
                live: entry.workerRunId === liveRunId,
                holder: SPINE_LABELS[tone],
              };
            case 'steps':
              return {
                kind: 'steps',
                key: `steps-${index}-${entry.startedAt}`,
                tone,
                line: stepsLine(entry),
                duration: stepsDuration(entry, now),
                holder: SPINE_LABELS[tone],
              };
            case 'person':
              return {
                kind: 'person',
                key: `person-${index}-${entry.at}`,
                tone,
                title: personTitle(entry),
                at: entry.at,
                rounds: this._personRounds(entry, questionNumbers.get(entry) ?? 0, now),
              };
          }
        }),
      };
    });
  });

  /** The issue and its last clarification round's number and status: a change in the last two is a round opening or closing. */
  private readonly _lastClarification: Signal<LastClarification | null> = computed(
    () => {
      const detail = this.detail();
      if (detail === null) {
        return null;
      }
      const rounds = buildClarifications(detail, this.providerType(), this._now());
      const last = rounds.length > 0 ? rounds[rounds.length - 1] : null;
      return {
        issueId: detail.id,
        key: last === null ? '' : `${last.number}:${last.status}`,
        announcement: clarificationAnnouncement(last),
      };
    },
    { equal: (a, b) => a?.issueId === b?.issueId && a?.key === b?.key },
  );

  private readonly _announcement: WritableSignal<string> = signal('');
  protected readonly announcement: Signal<string> = this._announcement.asReadonly();

  constructor() {
    effect(() => {
      const timeline = this._timeline();
      untracked(() => this.timelineChange.emit(timeline));
    });

    const timer = setInterval(() => this._now.set(Date.now()), CLOCK_TICK_MS);

    // The first clarifications an issue shows are not a change, and a detail reload (null in between) keeps the last
    // round seen, so a reload never replays the log.
    let seen: LastClarification | null = null;
    effect(() => {
      const last = this._lastClarification();
      if (last === null) {
        return;
      }
      untracked(() => {
        if (seen !== null && seen.issueId === last.issueId && seen.key !== last.key) {
          this._announcement.set(last.announcement);
        }
        seen = last;
      });
    });

    // Every new detail load refetches the Timeline, coalesced to one request in flight and one queued.
    let sub: Subscription | null = null;
    let queued = false;
    let loadedFor: string | null = null;
    const load = (issueId: string): void => {
      sub = this._service.getTimeline(issueId).subscribe((lookup) => {
        sub = null;
        if (issueId !== untracked(() => this.issueId())) {
          return;
        }
        if (lookup.kind === 'loaded') {
          this._failed.set(false);
          const first = loadedFor !== issueId;
          loadedFor = issueId;
          this._applyTimeline(lookup.timeline, first);
        } else {
          this._failed.set(true);
        }
        if (queued) {
          queued = false;
          load(issueId);
        }
      });
    };
    effect(() => {
      const detail = this.detail();
      const issueId = this.issueId();
      if (detail === null || detail.id !== issueId) {
        return;
      }
      untracked(() => {
        if (loadedFor !== null && loadedFor !== issueId) {
          sub?.unsubscribe();
          sub = null;
          queued = false;
          loadedFor = null;
          this._timeline.set(null);
        }
        if (sub !== null) {
          queued = true;
          return;
        }
        load(issueId);
      });
    });

    // A run that goes live opens, and stays open once it settles.
    effect(() => {
      const live = this._liveRunId();
      if (live !== null) {
        untracked(() => this._openRun(live));
      }
    });

    // A later `#run-<id>` fragment opens its run too.
    effect(() => {
      const runId = runIdFromFragment(this._fragment());
      if (runId !== null && untracked(() => this._timeline()) !== null) {
        untracked(() => this._reveal(runId));
      }
    });

    inject(DestroyRef).onDestroy(() => {
      clearInterval(timer);
      sub?.unsubscribe();
    });
  }

  protected isOpen(runId: string): boolean {
    return this._openRuns().has(runId);
  }

  protected toggleRun(runId: string): void {
    this._openRuns.update((open) => {
      const next = new Set(open);
      if (!next.delete(runId)) {
        next.add(runId);
      }
      return next;
    });
  }

  protected revealRun(runId: string): void {
    this._reveal(runId);
  }

  protected toggleRound(key: string): void {
    this._toggledRounds.update((keys) => {
      const next = new Set(keys);
      if (!next.delete(key)) {
        next.add(key);
      }
      return next;
    });
  }

  private _applyTimeline(timeline: IssueTimeline, first: boolean): void {
    this._timeline.set(timeline);
    if (!first) {
      return;
    }
    this._openRuns.set(new Set(timeline.focusRunId === null ? [] : [timeline.focusRunId]));
    this._toggledRounds.set(new Set());
    const runId = runIdFromFragment(untracked(() => this._fragment()));
    if (runId !== null) {
      this._reveal(runId);
    }
  }

  /** Opens the run, expands its round and scrolls to it once rendered. */
  private _reveal(runId: string): void {
    const timeline = this._timeline();
    const round = timeline?.rounds.find((r) => r.entries.some((e) => e.kind === 'run' && e.workerRunId === runId));
    if (timeline === null || round === undefined) {
      return;
    }
    this._openRun(runId);
    const key = roundKey(round);
    const expandedByDefault = defaultRoundKey(timeline) === key;
    this._toggledRounds.update((keys) => {
      const next = new Set(keys);
      if (expandedByDefault) {
        next.delete(key);
      } else {
        next.add(key);
      }
      return next;
    });
    afterNextRender(
      () => this._host.querySelector(`#${CSS.escape(runAnchorId(runId))}`)?.scrollIntoView({ block: 'start' }),
      { injector: this._injector },
    );
  }

  private _openRun(runId: string): void {
    if (!this._openRuns().has(runId)) {
      this._openRuns.update((open) => new Set([...open, runId]));
    }
  }

  private _personRounds(entry: TimelinePersonEntry, number: number, now: number): readonly ClarificationRoundView[] {
    const round = personClarification(entry);
    if (round === null) {
      return [];
    }
    const detail = this.detail();
    const awaiting = detail?.state === 'awaiting_input' ? (detail.stateDetails?.awaitingInput ?? null) : null;
    return [buildRound(round, number, this.providerType(), awaiting, now)];
  }
}

/** The round expanded unless toggled: the current one, else the newest. */
function defaultRoundKey(timeline: IssueTimeline): string | null {
  const round = timeline.rounds.find((r) => r.current) ?? timeline.rounds[0];
  return round === undefined ? null : roundKey(round);
}

/** A person entry as a clarification round, which renders its questions, input, feedback or decisions. */
function personClarification(entry: TimelinePersonEntry): Clarification | null {
  switch (entry.action) {
    case 'question':
      return entry.question === null
        ? null
        : {
          questions: entry.question.questions,
          input: entry.question.input,
          askedAt: entry.question.askedAt,
          answeredAt: entry.question.answeredAt,
          decisions: [...entry.decisions],
        };
    case 'feedback':
      return entry.feedback === null
        ? null
        : { questions: [], input: null, askedAt: entry.at, answeredAt: null, feedback: entry.feedback };
    case 'decided':
      return { questions: [], input: null, askedAt: entry.at, answeredAt: null, decisions: [...entry.decisions] };
    default:
      return null;
  }
}

function clarificationAnnouncement(last: ClarificationRoundView | null): string {
  if (last === null) {
    return '';
  }
  switch (last.status) {
    case 'open':
      return `Clarification round ${last.number} opened.`;
    case 'answered':
      return `Clarification round ${last.number} answered.`;
    case 'decided': {
      const count = last.decisions.length;
      return `Triage decided ${count} ${count === 1 ? 'question' : 'questions'} in round ${last.number}.`;
    }
    case 'unanswered':
      return `Clarification round ${last.number} continued without an answer.`;
    case 'requested':
      return `Round ${last.number}: review feedback received.`;
  }
}
