import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  InputSignal,
  OutputEmitterRef,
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
  viewChild,
} from '@angular/core';
import { LoadErrorComponent } from '../../../shared/components/load-error/load-error';
import { RouterLink } from '@angular/router';
import { StateBadgeComponent } from '../../../shared/components/state-badge/state-badge';
import { StepChipComponent } from '../../../shared/components/step-chip/step-chip';
import { StepChipView, stepChipFor } from '../../../shared/components/step-chip/step-chip.model';
import { SafeHrefPipe } from '../../../shared/pipes/safe-href.pipe';
import { STAGE_LABELS } from '../../board/board.model';
import { IssueDetail, IssueSummary } from '../../issues/issue.model';
import { LifecycleStep, currentStep, currentStepLabel } from '../../issues/lifecycle.model';
import { SecretFindingsComponent } from '../../issues/secret-findings/secret-findings';
import { WorkerRunDetail } from '../../workers/worker-run.model';
import { PaneActionsComponent } from '../pane-actions/pane-actions';
import { PaneLifecycleComponent } from './pane-lifecycle/pane-lifecycle';
import { CalloutLink, PaneAction, PaneCallout, buildCallout } from '../pane-callout.model';
import { providerTerminology } from '../../../shared/utils/provider.util';

const SAFE_HREF: SafeHrefPipe = new SafeHrefPipe();

let nextId = 0;

interface StatusView {
  readonly detail: IssueDetail;
  readonly callout: PaneCallout;
}

/**
 * Layer 2 of the issue pane: the stage, state badge and step chip, the lifecycle, then the one
 * callout chosen by `buildCallout` with its actions. It waits for the detail, showing skeleton bars
 * until it lands.
 */
@Component({
  selector: 'fd-pane-status',
  imports: [
    LoadErrorComponent,
    RouterLink,
    StateBadgeComponent,
    StepChipComponent,
    SafeHrefPipe,
    SecretFindingsComponent,
    PaneActionsComponent,
    PaneLifecycleComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './pane-status.html',
  styleUrl: './pane-status.scss',
})
export class PaneStatusComponent {
  /** The loaded detail of the pane's issue; null until it lands. */
  readonly detail: InputSignal<IssueDetail | null> = input.required<IssueDetail | null>();
  readonly run: InputSignal<WorkerRunDetail | null> = input.required<WorkerRunDetail | null>();
  readonly summary: InputSignal<IssueSummary | null> = input.required<IssueSummary | null>();
  /** The issue's 1-based place in the dispatch queue, or null. */
  readonly queuePosition: InputSignal<number | null> = input<number | null>(null);
  readonly error: InputSignal<string | null> = input<string | null>(null);
  readonly retry: OutputEmitterRef<void> = output<void>();

  protected readonly listHeadingId = `pane-callout-list-${nextId}`;
  protected readonly findingsHeadingId = `pane-callout-findings-${nextId++}`;

  protected readonly view: Signal<StatusView | null> = computed(() => {
    const detail = this.detail();
    if (detail === null) {
      return null;
    }
    return { detail, callout: buildCallout(detail, this.run(), this.summary(), this.queuePosition()) };
  });

  /** The callout's links, less the pull request's: the page header already links it. */
  protected readonly links: Signal<readonly CalloutLink[]> = computed(() => {
    const links = this.view()?.callout.links ?? [];
    const prLabel = `View ${providerTerminology(this.summary()?.providerType ?? '').prAbbrev}`;
    return links.filter((link) => link.label !== prLabel);
  });

  /** The primary link's href when it passes the same rule as `safeHref`; null hides the link. */
  protected readonly primaryHref: Signal<string | null> = computed(() =>
    SAFE_HREF.transform(this.view()?.callout.primaryLink?.href),
  );

  protected readonly stageLabel: Signal<string | null> = computed(() => {
    const stage = this.summary()?.stage ?? null;
    if (stage === 'done') {
      return 'Done';
    }
    return stage === null ? null : STAGE_LABELS[stage];
  });

  protected readonly currentStep: Signal<LifecycleStep | null> = computed(() =>
    currentStep(this.summary()?.lifecycle),
  );

  protected readonly stepChip: Signal<StepChipView | null> = computed(() =>
    stepChipFor(this.currentStep(), providerTerminology(this.summary()?.providerType ?? 'github').prAbbrev),
  );

  /** The served lifecycle path; null on a deep link before the board's summary lands, or when empty. */
  protected readonly lifecycle: Signal<readonly LifecycleStep[] | null> = computed(() => {
    const lifecycle = this.summary()?.lifecycle ?? [];
    return lifecycle.length > 0 ? lifecycle : null;
  });

  private readonly _announcement: WritableSignal<string> = signal('');
  protected readonly announcement: Signal<string> = this._announcement.asReadonly();

  private readonly _title: Signal<string | null> = computed(() => this.view()?.callout.title ?? null);
  private readonly _stepLabel: Signal<string | null> = computed(() =>
    currentStepLabel(this.summary()?.lifecycle),
  );
  private readonly _round: Signal<number | null> = computed(() => this.summary()?.round ?? null);
  private readonly _calloutTitle: Signal<ElementRef<HTMLElement> | undefined> =
    viewChild<ElementRef<HTMLElement>>('calloutTitle');
  private readonly _injector = inject(Injector);

  // Set when an action succeeds: the detail it was taken on, so focus moves once a newer one lands.
  private _focusAfterDetail: IssueDetail | null = null;

  constructor() {
    let previousTitle: string | null = null;
    let previousStep: string | null = null;
    let previousRound: number | null = null;
    // One message for all three, so a change to several at once is announced whole. The first value
    // of each is not a change; the pane heading already announced the issue.
    effect(() => {
      const title = this._title();
      const step = this._stepLabel();
      const round = this._round();
      const changes: string[] = [];
      if (title !== null && previousTitle !== null && title !== previousTitle) {
        changes.push(`Status: ${title}`);
      }
      if (step !== null && previousStep !== null && step !== previousStep) {
        changes.push(`Step: ${step}`);
      }
      if (round !== null && previousRound !== null && round !== previousRound) {
        changes.push(`Round ${round}`);
      }
      if (changes.length > 0) {
        this._announcement.set(changes.join('. '));
      }
      previousTitle = title ?? previousTitle;
      previousStep = step ?? previousStep;
      previousRound = round ?? previousRound;
    });

    effect(() => {
      const detail = this.detail();
      const pending = untracked(() => this._focusAfterDetail);
      if (pending !== null && detail !== null && detail !== pending) {
        this._focusAfterDetail = null;
        this._focusTitle();
      }
    });
  }

  /**
   * Focus moves to the callout title once the reloaded detail lands. When the reload already
   * landed and removed the action, it moves now.
   */
  protected onActionSucceeded(action: PaneAction): void {
    const view = this.view();
    if (view === null) {
      return;
    }
    if (!view.callout.actions.includes(action)) {
      this._focusTitle();
      return;
    }
    this._focusAfterDetail = view.detail;
  }

  protected focusTitle(): void {
    this._focusTitle();
  }

  private _focusTitle(): void {
    afterNextRender(() => this._calloutTitle()?.nativeElement.focus(), { injector: this._injector });
  }
}
