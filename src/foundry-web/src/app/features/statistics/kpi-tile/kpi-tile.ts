import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Kpi } from '../kpi.model';
import { SparklineComponent } from '../sparkline/sparkline';

const TONE_WORD = { good: 'better', bad: 'worse', neutral: 'no better or worse' } as const;

/** One headline figure: its range total, its change against the previous range, and a sparkline per bucket. */
@Component({
  selector: 'fd-kpi-tile',
  imports: [SparklineComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <p class="kpi-tile__label">{{ kpi().label }}</p>
    <p class="kpi-tile__value">{{ kpi().value }}</p>
    @if (kpi().change; as change) {
      <p class="kpi-tile__change" [class]="'kpi-tile__change kpi-tile__change--' + change.tone">
        <span aria-hidden="true">{{ change.rising ? '▲' : '▼' }}</span>
        {{ change.text }}
        <span class="sr-only">, {{ toneWord() }}</span>
        <span class="kpi-tile__versus">vs previous</span>
      </p>
    } @else {
      <p class="kpi-tile__change kpi-tile__change--none">{{ comparison() ? 'No comparison' : '' }}</p>
    }
    <fd-sparkline class="kpi-tile__sparkline" [values]="kpi().sparkline" />
  `,
  styles: `
    :host {
      background: var(--fd-bg-card);
      border: 1px solid var(--fd-border-default);
      border-radius: var(--fd-radius-md);
      display: flex;
      flex-direction: column;
      gap: var(--fd-spacing-xs);
      min-width: 0;
      padding: var(--fd-spacing-md) var(--fd-spacing-lg);
    }
    p {
      margin: 0;
    }
    .kpi-tile__label {
      color: var(--fd-text-secondary);
      font-size: 0.8125rem;
      font-weight: 600;
    }
    .kpi-tile__value {
      color: var(--fd-text-primary);
      font-size: 1.5rem;
      font-variant-numeric: tabular-nums;
      font-weight: 600;
    }
    .kpi-tile__change {
      font-size: 0.75rem;
      font-weight: 600;
      min-height: 1.125rem;
    }
    .kpi-tile__change--good {
      color: var(--fd-text-success);
    }
    .kpi-tile__change--bad {
      color: var(--fd-text-error);
    }
    .kpi-tile__change--neutral,
    .kpi-tile__change--none {
      color: var(--fd-text-secondary);
    }
    .kpi-tile__versus {
      color: var(--fd-text-secondary);
      font-weight: 400;
      margin-inline-start: var(--fd-spacing-xs);
    }
    .kpi-tile__sparkline {
      margin-top: auto;
    }
  `,
})
export class KpiTileComponent {
  readonly kpi = input.required<Kpi>();
  /** Whether the range has a previous range to compare with; `All` has none. */
  readonly comparison = input(true);

  protected readonly toneWord = computed(() => TONE_WORD[this.kpi().change?.tone ?? 'neutral']);
}
