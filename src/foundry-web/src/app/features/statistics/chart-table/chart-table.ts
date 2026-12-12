import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { TableData } from '../chart.model';

/** The figures behind a chart, as a table. */
@Component({
  selector: 'fd-chart-table',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="chart-table" tabindex="0" role="region" [attr.aria-label]="caption()">
      <table class="chart-table__table">
        <caption class="sr-only">{{ caption() }}</caption>
        <thead>
          <tr>
            <th scope="col">{{ data().rowHeader }}</th>
            @for (column of data().columns; track column) {
              <th scope="col" class="chart-table__number">{{ column }}</th>
            }
          </tr>
        </thead>
        <tbody>
          @for (row of data().rows; track row.label) {
            <tr>
              <th scope="row">{{ row.label }}</th>
              @for (value of row.cells; track $index) {
                <td class="chart-table__number">{{ value }}</td>
              }
            </tr>
          } @empty {
            <tr>
              <td [attr.colspan]="data().columns.length + 1">No data in this range</td>
            </tr>
          }
        </tbody>
      </table>
    </div>
  `,
  styles: `
    :host {
      display: block;
      min-width: 0;
    }
    .chart-table {
      max-height: 16rem;
      overflow: auto;

      &:focus-visible {
        outline: 2px solid var(--fd-text-link);
        outline-offset: 2px;
      }
    }
    .chart-table__table {
      border-collapse: collapse;
      color: var(--fd-text-primary);
      font-size: 0.75rem;
      width: 100%;
    }
    th,
    td {
      border-bottom: 1px solid var(--fd-border-muted);
      padding: var(--fd-spacing-xs) var(--fd-spacing-sm);
      text-align: start;
      white-space: nowrap;
    }
    thead th {
      background: var(--fd-bg-card);
      color: var(--fd-text-secondary);
      font-weight: 600;
      position: sticky;
      top: 0;
    }
    tbody th {
      font-weight: 500;
    }
    .chart-table__number {
      font-variant-numeric: tabular-nums;
      text-align: end;
    }
  `,
})
export class ChartTableComponent {
  readonly data = input.required<TableData>();
  readonly caption = input.required<string>();
}
