import { ChangeDetectionStrategy, Component, input, signal } from '@angular/core';
import { ChartTableComponent } from '../chart-table/chart-table';
import { ChartSeries, TableData } from '../chart.model';

let nextId = 0;

/**
 * The frame every chart sits in: its title, a legend when it has two or more series, and a toggle between the chart
 * and the same figures as a table.
 */
@Component({
  selector: 'fd-chart-card',
  imports: [ChartTableComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="chart-card" [attr.aria-labelledby]="headingId">
      <header class="chart-card__header">
        <div class="chart-card__titles">
          <h3 class="chart-card__title" [id]="headingId">{{ heading() }}</h3>
          @if (subtitle()) {
            <p class="chart-card__subtitle">{{ subtitle() }}</p>
          }
        </div>
        <button
          type="button"
          class="chart-card__toggle"
          [attr.aria-pressed]="showTable()"
          (click)="showTable.set(!showTable())"
        >
          Table
        </button>
      </header>
      @if (legend().length >= 2) {
        <ul class="chart-card__legend" aria-label="Legend">
          @for (series of legend(); track series.key) {
            <li class="chart-card__legend-item">
              <span class="chart-card__swatch" [style.background]="series.color" aria-hidden="true"></span>
              {{ series.label }}
            </li>
          }
        </ul>
      }
      @if (showTable()) {
        <fd-chart-table [data]="table()" [caption]="heading()" />
      } @else {
        <ng-content />
      }
    </section>
  `,
  styles: `
    :host {
      display: block;
      min-width: 0;
    }
    .chart-card {
      background: var(--fd-bg-card);
      border: 1px solid var(--fd-border-default);
      border-radius: var(--fd-radius-md);
      display: flex;
      flex-direction: column;
      gap: var(--fd-spacing-sm);
      height: 100%;
      padding: var(--fd-spacing-lg);
    }
    .chart-card__header {
      align-items: flex-start;
      display: flex;
      gap: var(--fd-spacing-sm);
      justify-content: space-between;
    }
    .chart-card__titles {
      min-width: 0;
    }
    .chart-card__title {
      color: var(--fd-text-primary);
      font-size: 0.875rem;
      font-weight: 600;
      margin: 0;
    }
    .chart-card__subtitle {
      color: var(--fd-text-secondary);
      font-size: 0.75rem;
      margin: 2px 0 0;
    }
    .chart-card__toggle {
      background: transparent;
      border: 1px solid var(--fd-border-control);
      border-radius: var(--fd-radius-sm);
      color: var(--fd-text-secondary);
      cursor: pointer;
      flex: none;
      font: inherit;
      font-size: 0.75rem;
      min-height: 28px;
      padding: 0 var(--fd-spacing-sm);

      &[aria-pressed='true'] {
        background: var(--fd-bg-card-hover);
        color: var(--fd-text-primary);
      }

      &:focus-visible {
        outline: 2px solid var(--fd-text-link);
        outline-offset: 2px;
      }

      @media (any-pointer: coarse) {
        min-height: 44px;
      }
    }
    .chart-card__legend {
      display: flex;
      flex-wrap: wrap;
      gap: var(--fd-spacing-xs) var(--fd-spacing-md);
      list-style: none;
      margin: 0;
      padding: 0;
    }
    .chart-card__legend-item {
      align-items: center;
      color: var(--fd-text-secondary);
      display: flex;
      font-size: 0.75rem;
      gap: var(--fd-spacing-xs);
    }
    .chart-card__swatch {
      border-radius: 2px;
      height: 10px;
      width: 10px;
    }
  `,
})
export class ChartCardComponent {
  readonly heading = input.required<string>();
  readonly subtitle = input<string | null>(null);
  readonly legend = input<readonly ChartSeries[]>([]);
  readonly table = input.required<TableData>();

  protected readonly headingId = `chart-card-${nextId++}`;
  protected readonly showTable = signal(false);
}
