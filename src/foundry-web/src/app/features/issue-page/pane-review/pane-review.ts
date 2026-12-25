import {
  ChangeDetectionStrategy,
  Component,
  InputSignal,
  Signal,
  WritableSignal,
  computed,
  effect,
  input,
  signal,
  untracked,
} from '@angular/core';
import { WorkerRunDetail } from '../../workers/worker-run.model';
import { PaneReview, buildReview } from './pane-review.model';

let nextId = 0;

/** A review run's verdict (ADR 0113), as its opened Timeline entry shows it. Renders nothing for a run without one. */
@Component({
  selector: 'fd-pane-review',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './pane-review.html',
  styleUrl: './pane-review.scss',
})
export class PaneReviewComponent {
  readonly run: InputSignal<WorkerRunDetail> = input.required<WorkerRunDetail>();

  // The page renders several review runs at once, so ids cannot be fixed strings.
  private readonly _id = nextId++;
  protected readonly summaryId = `pane-review-summary-${this._id}`;
  protected readonly adjustmentsId = `pane-review-adjustments-${this._id}`;

  protected readonly review: Signal<PaneReview | null> = computed(() => buildReview(this.run()));

  private readonly _summaryExpanded: WritableSignal<boolean> = signal(false);
  protected readonly summaryExpanded: Signal<boolean> = this._summaryExpanded.asReadonly();

  constructor() {
    effect(() => {
      this.run().workerRunId;
      untracked(() => this._summaryExpanded.set(false));
    });
  }

  protected toggleSummary(): void {
    this._summaryExpanded.update((v) => !v);
  }
}
