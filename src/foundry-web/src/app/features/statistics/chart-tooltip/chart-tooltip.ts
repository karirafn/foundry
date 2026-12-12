import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { TooltipLine } from '../chart.model';

/**
 * The tooltip every chart shares: the point's name, then one line per series with the value first. Text stays in text
 * colours; a swatch beside it carries the series identity.
 */
@Component({
  selector: 'fd-chart-tooltip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <p class="chart-tooltip__title">{{ title() }}</p>
    <ul class="chart-tooltip__lines">
      @for (line of lines(); track line.name) {
        <li class="chart-tooltip__line">
          @if (line.color) {
            <span class="chart-tooltip__swatch" [style.background]="line.color" aria-hidden="true"></span>
          }
          <span class="chart-tooltip__value">{{ line.value }}</span>
          <span class="chart-tooltip__name">{{ line.name }}</span>
        </li>
      }
    </ul>
    @if (note()) {
      <p class="chart-tooltip__note">{{ note() }}</p>
    }
  `,
  styles: `
    :host {
      background: var(--fd-bg-page);
      border: 1px solid var(--fd-border-default);
      border-radius: var(--fd-radius-sm);
      box-shadow: 0 4px 12px rgba(0, 0, 0, 0.4);
      color: var(--fd-text-primary);
      display: block;
      font-size: 0.75rem;
      max-width: 16rem;
      /* Absolutely positioned inside a narrow chart: without this it shrinks to the space left of its anchor. */
      width: max-content;
      padding: var(--fd-spacing-sm) var(--fd-spacing-md);
      pointer-events: none;
    }
    .chart-tooltip__title {
      font-weight: 600;
      margin: 0 0 var(--fd-spacing-xs);
    }
    .chart-tooltip__lines {
      display: grid;
      gap: 2px;
      list-style: none;
      margin: 0;
      padding: 0;
    }
    .chart-tooltip__line {
      align-items: center;
      display: flex;
      gap: var(--fd-spacing-sm);
    }
    .chart-tooltip__swatch {
      border-radius: 2px;
      flex: none;
      height: 8px;
      width: 8px;
    }
    .chart-tooltip__value {
      font-variant-numeric: tabular-nums;
      font-weight: 600;
      white-space: nowrap;
    }
    .chart-tooltip__name {
      color: var(--fd-text-secondary);
      min-width: 0;
      overflow-wrap: break-word;
    }
    .chart-tooltip__note {
      color: var(--fd-text-secondary);
      margin: var(--fd-spacing-xs) 0 0;
    }
  `,
})
export class ChartTooltipComponent {
  readonly title = input.required<string>();
  readonly lines = input.required<readonly TooltipLine[]>();
  readonly note = input<string | null>(null);
}
