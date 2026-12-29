import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { DeadLetters } from '../reliability.model';
import { formatCount } from '../statistics.format';

/**
 * The outbox dead-letter count as one current figure, not a chart: it is the number at the time of the reading, so
 * the range does not apply. Any dead letter is a warning, stated with an icon and words as well as colour.
 */
@Component({
  selector: 'fd-dead-letters-tile',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="dead-letters-tile" aria-labelledby="dead-letters-heading">
      <h3 id="dead-letters-heading" class="dead-letters-tile__label">Outbox dead letters</h3>
      <p class="dead-letters-tile__subtitle">Current count; the range does not apply</p>
      <p class="dead-letters-tile__value">{{ count(deadLetters().count) }}</p>
      @if (deadLetters().count === null) {
        <p class="dead-letters-tile__status dead-letters-tile__status--neutral">No count recorded</p>
      } @else if (deadLetters().tone === 'warning') {
        <p class="dead-letters-tile__status dead-letters-tile__status--warning">
          <span aria-hidden="true">⚠</span> {{ count(deadLetters().count) }} dead letters
        </p>
      } @else {
        <p class="dead-letters-tile__status dead-letters-tile__status--neutral">No dead letters</p>
      }
    </section>
  `,
  styles: `
    :host {
      display: block;
      min-width: 0;
    }
    .dead-letters-tile {
      background: var(--fd-bg-card);
      border: 1px solid var(--fd-border-default);
      border-radius: var(--fd-radius-md);
      display: flex;
      flex-direction: column;
      gap: var(--fd-spacing-xs);
      height: 100%;
      padding: var(--fd-spacing-md) var(--fd-spacing-lg);
    }
    h3,
    p {
      margin: 0;
    }
    .dead-letters-tile__label {
      color: var(--fd-text-primary);
      font-size: 0.875rem;
      font-weight: 600;
    }
    .dead-letters-tile__subtitle {
      color: var(--fd-text-secondary);
      font-size: 0.75rem;
    }
    .dead-letters-tile__value {
      color: var(--fd-text-primary);
      font-size: 1.5rem;
      font-variant-numeric: tabular-nums;
      font-weight: 600;
      margin-top: var(--fd-spacing-sm);
    }
    .dead-letters-tile__status {
      font-size: 0.75rem;
      font-weight: 600;
    }
    .dead-letters-tile__status--neutral {
      color: var(--fd-text-secondary);
    }
    .dead-letters-tile__status--warning {
      color: var(--fd-text-warning);
    }
  `,
})
export class DeadLettersTileComponent {
  readonly deadLetters = input.required<DeadLetters>();

  protected count(value: number | null): string {
    return formatCount(value);
  }
}
