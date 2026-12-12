import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { ChartTooltipComponent } from '../chart-tooltip/chart-tooltip';
import { RankedChartData, TooltipLine } from '../chart.model';

/**
 * Horizontal bars ranked by their total over the range, all in one colour: the label names each bar. Hovering or
 * focusing a bar shows its figure.
 */
@Component({
  selector: 'fd-ranked-bar-chart',
  imports: [ChartTooltipComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (data().bars.length === 0) {
      <p class="ranked-bar-chart__empty">{{ emptyText() }}</p>
    } @else {
      <ul class="ranked-bar-chart" [attr.aria-label]="label()">
        @for (bar of data().bars; track bar.key; let i = $index) {
          <li
            class="ranked-bar-chart__row"
            tabindex="0"
            [attr.aria-label]="data().format(bar.value) + ' ' + bar.label"
            (mouseenter)="active.set(i)"
            (mouseleave)="active.set(null)"
            (focus)="active.set(i)"
            (blur)="active.set(null)"
          >
            <span class="ranked-bar-chart__label" [attr.title]="bar.label">{{ bar.label }}</span>
            <svg class="ranked-bar-chart__track" viewBox="0 0 100 10" preserveAspectRatio="none" aria-hidden="true">
              <rect class="ranked-bar-chart__bar" x="0" y="0" height="10" [attr.width]="width(bar.value)" />
            </svg>
            <span class="ranked-bar-chart__value">{{ data().format(bar.value) }}</span>
            @if (active() === i && tooltip(); as tip) {
              <fd-chart-tooltip class="ranked-bar-chart__tooltip" [title]="tip.title" [lines]="tip.lines" [note]="tip.note" />
            }
          </li>
        }
      </ul>
    }
  `,
  styles: `
    :host {
      display: block;
    }
    .ranked-bar-chart {
      display: grid;
      gap: var(--fd-spacing-xs);
      list-style: none;
      margin: 0;
      padding: 0;
    }
    .ranked-bar-chart__row {
      align-items: center;
      border-radius: var(--fd-radius-sm);
      display: grid;
      font-size: 0.8125rem;
      gap: var(--fd-spacing-sm);
      grid-template-columns: minmax(0, 9rem) minmax(0, 1fr) auto;
      min-height: 28px;
      padding: 0 var(--fd-spacing-xs);
      position: relative;

      &:hover,
      &:focus-visible {
        background: var(--fd-bg-card-hover);
      }

      &:focus-visible {
        outline: 2px solid var(--fd-text-link);
        outline-offset: 1px;
      }
    }
    .ranked-bar-chart__label {
      color: var(--fd-text-primary);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .ranked-bar-chart__track {
      display: block;
      height: 12px;
      width: 100%;
    }
    .ranked-bar-chart__bar {
      fill: var(--fd-series-1);
    }
    .ranked-bar-chart__value {
      color: var(--fd-text-secondary);
      font-variant-numeric: tabular-nums;
      text-align: end;
      white-space: nowrap;
    }
    .ranked-bar-chart__tooltip {
      inset-inline-end: 0;
      position: absolute;
      top: 100%;
      z-index: 1;
    }
    .ranked-bar-chart__empty {
      color: var(--fd-text-secondary);
      font-size: 0.8125rem;
      margin: var(--fd-spacing-lg) 0;
      text-align: center;
    }
  `,
})
export class RankedBarChartComponent {
  readonly data = input.required<RankedChartData>();
  readonly label = input.required<string>();
  readonly emptyText = input('No data in this range');

  protected readonly active = signal<number | null>(null);

  private readonly max = computed(() => Math.max(0, ...this.data().bars.map((b) => b.value)));

  protected readonly tooltip = computed(() => {
    const index = this.active();
    const bar = index === null ? undefined : this.data().bars[index];
    if (bar === undefined) {
      return null;
    }
    const lines: TooltipLine[] = [{ value: this.data().format(bar.value), name: this.label(), color: null }];
    const notes = [bar.unknown > 0 ? `${bar.unknown} unknown` : null, bar.smallSample ? 'Small sample' : null].filter(Boolean);
    return { title: bar.label, lines, note: notes.length > 0 ? notes.join(' · ') : null };
  });

  protected width(value: number): number {
    const max = this.max();
    return max > 0 ? Math.max(0, (value / max) * 100) : 0;
  }
}
