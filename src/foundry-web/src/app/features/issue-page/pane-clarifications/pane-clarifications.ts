import { ChangeDetectionStrategy, Component, InputSignal, WritableSignal, input, signal } from '@angular/core';
import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { SafeHrefPipe } from '../../../shared/pipes/safe-href.pipe';
import { ClarificationRoundView, RoundStatus } from './pane-clarifications.model';

let nextId = 0;

/**
 * Clarification rounds (ADR 0096, #757) as the Timeline's person entries show them: each round's questions, the input
 * that arrived and when, and, for the open round, how its post stands, how long it has waited and its reminder. The
 * round's actions stay with the Now block's other actions. Answering happens on the provider thread.
 */
@Component({
  selector: 'fd-pane-clarifications',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, NgTemplateOutlet, SafeHrefPipe],
  templateUrl: './pane-clarifications.html',
  styleUrl: './pane-clarifications.scss',
})
export class PaneClarificationsComponent {
  readonly rounds: InputSignal<readonly ClarificationRoundView[]> = input.required<readonly ClarificationRoundView[]>();
  /** The issue the questions were posted on, which names the link to them. */
  readonly issueNumber: InputSignal<number | null> = input<number | null>(null);

  // The page renders several entries' rounds at once, so ids cannot be fixed strings.
  protected readonly idPrefix = `pane-clarifications-${nextId++}`;

  private readonly _expanded: WritableSignal<ReadonlySet<string>> = signal(new Set<string>());

  protected roundId(round: ClarificationRoundView, part: string): string {
    return `${this.idPrefix}-r${round.number}-${part}`;
  }

  protected isExpanded(round: ClarificationRoundView, comment: string): boolean {
    return this._expanded().has(`${round.number}-${comment}`);
  }

  protected toggle(round: ClarificationRoundView, comment: string): void {
    const key = `${round.number}-${comment}`;
    this._expanded.update((keys) => {
      const next = new Set(keys);
      if (!next.delete(key)) {
        next.add(key);
      }
      return next;
    });
  }

  protected chipTone(status: RoundStatus): string {
    switch (status) {
      case 'open':
        return 'warning';
      case 'answered':
        return 'success';
      case 'decided':
        return 'neutral';
      case 'unanswered':
        return 'neutral';
      case 'requested':
        return 'neutral';
    }
  }
}
