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
import { RouterLink } from '@angular/router';
import { IssueSummary } from '../../issues/issue.model';
import { IssueOrigin, IssueOriginState } from '../../issue-page/issue-origin';
import { CardPhase } from '../board-state.service';
import { IssueRefComponent } from '../issue-ref/issue-ref';

/**
 * The board's issue row, one five-track grid for every band: a projected `[rowLead]`, the repository
 * and number, the title as the row's one link to the issue's page (a button on the audit's row), a projected `[rowBar]` and `[rowMarker]`. A track a
 * band has nothing for stays empty. An optional second line carries `[rowExplanation]` under the
 * title and a projected `fd-row-action` (button under the marker, error under the bar).
 */
@Component({
  selector: 'fd-board-row',
  imports: [IssueRefComponent, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    '[attr.data-issue-id]': 'issue()?.id ?? null',
    '[style.view-transition-name]': "'fd-card-' + key()",
    '[style.view-transition-class]': "'fd-card'",
  },
  templateUrl: './board-row.html',
  styleUrl: './board-row.scss',
})
export class BoardRowComponent {
  /** The issue the row shows; null for the audit's row, which has no issue and names itself with `titleText`. */
  readonly issue: InputSignal<IssueSummary | null> = input<IssueSummary | null>(null);
  /** The title of a row with no issue. */
  readonly titleText: InputSignal<string> = input<string>('');
  /** The title button's accessible name, for a row with no issue. */
  readonly ariaLabel: InputSignal<string | null> = input<string | null>(null);
  /** The next issue to dispatch: tinted, with a leading rule. */
  readonly next: InputSignal<boolean> = input<boolean>(false);
  readonly phase: InputSignal<CardPhase> = input<CardPhase>('live');
  /** Names a revision round past the first in the title's tooltip and label, for bands with no room for a chip. */
  readonly showRound: InputSignal<boolean> = input<boolean>(false);
  readonly moved: InputSignal<boolean> = input<boolean>(false);
  /** The list the row sits in, which the issue page's breadcrumb leads back to. */
  readonly origin: InputSignal<IssueOrigin> = input<IssueOrigin>('board');
  /** The title of a row with no issue was pressed. */
  readonly pressed: OutputEmitterRef<void> = output<void>();

  protected readonly originState: Signal<IssueOriginState> = computed(() => ({ origin: this.origin() }));

  // The audit is the one row with no issue, and at most one exists; its key is the glide name's suffix.
  protected readonly key: Signal<string> = computed(() => this.issue()?.id ?? 'audit');
  protected readonly text: Signal<string> = computed(() => this.issue()?.title ?? this.titleText());
  protected readonly idBase: Signal<string> = computed(() => `board-row-${this.key()}`);
  private readonly _round: Signal<number | null> = computed(() => {
    const issue = this.issue();
    return this.showRound() && issue !== null && issue.round > 1 ? issue.round : null;
  });
  protected readonly label: Signal<string> = computed(() => {
    const issue = this.issue();
    if (issue === null) {
      return this.ariaLabel() ?? this.titleText();
    }
    const round = this._round();
    const base = `${issue.title}, #${issue.issueNumber}`;
    return round === null ? base : `${base}, Round ${round}`;
  });
  protected readonly tooltip: Signal<string> = computed(() => {
    const round = this._round();
    return round === null ? this.text() : `${this.text()} · Round ${round}`;
  });
  protected readonly conflict: Signal<ConflictWait | null> = computed(() => {
    const issue = this.issue();
    const holder = issue?.conflictWaitsFor;
    if (issue === null || holder == null) {
      return null;
    }
    return {
      holder,
      text: `Conflicts with the default branch — fix waits for #${holder}`,
      holderUrl: siblingIssueUrl(issue.url, holder),
    };
  });
  protected readonly describedBy: Signal<string> = computed(() => {
    const base = this.idBase();
    const ids = `${base}-lead ${base}-repo ${base}-marker ${base}-why`;
    return this.conflict() === null ? ids : `${ids} ${base}-conflict`;
  });
}

interface ConflictWait {
  readonly holder: number;
  readonly text: string;
  /** Null when the row's issue url does not end in its number, so the holder's page cannot be derived. */
  readonly holderUrl: string | null;
}

// Both providers end an issue URL in its number within the repository (GitHub `/issues/N`, GitLab `/-/issues/N`),
// so the holder's page is the row's URL with that number swapped.
function siblingIssueUrl(url: string, issueNumber: number): string | null {
  const match = /^(.*\/)\d+\/?$/.exec(url);
  return match === null ? null : `${match[1]}${issueNumber}`;
}
