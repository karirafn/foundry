import {
  ChangeDetectionStrategy,
  Component,
  InputSignal,
  OutputEmitterRef,
  Signal,
  computed,
  input,
  output,
} from '@angular/core';
import { IssueSummary } from '../../issues/issue.model';
import { CardPhase } from '../board-state.service';
import { IssueRefComponent } from '../issue-ref/issue-ref';

/**
 * The board's issue row, one five-track grid for every band: a projected `[rowLead]`, the repository
 * and number, the title as the row's one button, a projected `[rowBar]` and `[rowMarker]`. A track a
 * band has nothing for stays empty. An optional second line carries `[rowExplanation]` under the
 * title and a projected `fd-row-action` (button under the marker, error under the bar).
 */
@Component({
  selector: 'fd-board-row',
  imports: [IssueRefComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '[attr.data-issue-id]': 'issue().id',
    '[style.view-transition-name]': "'fd-card-' + issue().id",
    '[style.view-transition-class]': "'fd-card'",
  },
  templateUrl: './board-row.html',
  styleUrl: './board-row.scss',
})
export class BoardRowComponent {
  readonly issue: InputSignal<IssueSummary> = input.required<IssueSummary>();
  /** The next issue to dispatch: tinted, with a leading rule. */
  readonly next: InputSignal<boolean> = input<boolean>(false);
  readonly phase: InputSignal<CardPhase> = input<CardPhase>('live');
  /** Names a revision round past the first in the title's tooltip and label, for bands with no room for a chip. */
  readonly showRound: InputSignal<boolean> = input<boolean>(false);
  readonly moved: InputSignal<boolean> = input<boolean>(false);
  /** Emits the row's button, so focus can return to it when the pane closes. */
  readonly open: OutputEmitterRef<HTMLElement> = output<HTMLElement>();

  protected readonly idBase: Signal<string> = computed(() => `board-row-${this.issue().id}`);
  private readonly _round: Signal<number | null> = computed(() =>
    this.showRound() && this.issue().round > 1 ? this.issue().round : null,
  );
  protected readonly label: Signal<string> = computed(() => {
    const round = this._round();
    const base = `${this.issue().title}, #${this.issue().issueNumber}`;
    return round === null ? base : `${base}, Round ${round}`;
  });
  protected readonly tooltip: Signal<string> = computed(() => {
    const round = this._round();
    return round === null ? this.issue().title : `${this.issue().title} · Round ${round}`;
  });
  protected readonly describedBy: Signal<string> = computed(() => {
    const base = this.idBase();
    return `${base}-lead ${base}-repo ${base}-marker ${base}-why`;
  });
}
