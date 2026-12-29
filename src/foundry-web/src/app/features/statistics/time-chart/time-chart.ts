import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { ChartTooltipComponent } from '../chart-tooltip/chart-tooltip';
import { TimeChartData, TooltipLine, niceCountMax, niceMax } from '../chart.model';
import { NO_DATA_TEXT, formatBucket, formatBucketShort } from '../statistics.format';

export type TimeChartKind = 'stacked-bar' | 'line';

const WIDTH = 400;
const HEIGHT = 200;
const LEFT = 44;
const RIGHT = 8;
const TOP = 8;
const BOTTOM = 22;
const PLOT_W = WIDTH - LEFT - RIGHT;
const PLOT_H = HEIGHT - TOP - BOTTOM;

interface Segment {
  readonly key: string;
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
  readonly color: string;
  readonly live: boolean;
}

/**
 * A chart over time buckets, as stacked bars or as lines. A bucket with no data is a gap, never a zero. Hovering a
 * bucket, or moving through them with the arrow keys once the chart has focus, shows every series at that bucket.
 */
@Component({
  selector: 'fd-time-chart',
  imports: [ChartTooltipComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="time-chart">
      <svg
        class="time-chart__svg"
        [attr.viewBox]="viewBox"
        role="img"
        tabindex="0"
        [attr.aria-label]="ariaLabel()"
        (mouseleave)="active.set(null)"
        (focus)="onFocus()"
        (blur)="active.set(null)"
        (keydown)="onKey($event)"
      >
        @for (tick of ticks(); track tick.y) {
          <line class="time-chart__grid" [attr.x1]="left" [attr.x2]="right" [attr.y1]="tick.y" [attr.y2]="tick.y" />
          @if (!empty()) {
            <text class="time-chart__axis" [attr.x]="left - 6" [attr.y]="tick.y" text-anchor="end" dominant-baseline="middle">
              {{ tick.label }}
            </text>
          }
        }
        @for (label of xLabels(); track label.x) {
          <text class="time-chart__axis" [attr.x]="label.x" [attr.y]="height - 6" [attr.text-anchor]="label.anchor">
            {{ label.text }}
          </text>
        }
        @if (active() !== null) {
          <rect
            class="time-chart__highlight"
            [attr.x]="slotX(active()!)"
            [attr.y]="top"
            [attr.width]="slot()"
            [attr.height]="plotHeight"
          />
        }
        @if (kind() === 'stacked-bar') {
          @for (segment of segments(); track segment.key) {
            <rect
              class="time-chart__bar"
              [class.time-chart__bar--live]="segment.live"
              [attr.x]="segment.x"
              [attr.y]="segment.y"
              [attr.width]="segment.width"
              [attr.height]="segment.height"
              [attr.fill]="segment.color"
            />
          }
        } @else {
          @for (line of lines(); track line.key) {
            <path class="time-chart__line" [attr.d]="line.path" [attr.stroke]="line.color" />
            @for (dot of line.dots; track dot.x) {
              <circle class="time-chart__dot" [attr.cx]="dot.x" [attr.cy]="dot.y" r="3" [attr.fill]="line.color" />
            }
          }
        }
        @for (point of data().points; track point.start; let i = $index) {
          <rect
            class="time-chart__hit"
            [attr.x]="slotX(i)"
            [attr.y]="top"
            [attr.width]="slot()"
            [attr.height]="plotHeight"
            (mouseenter)="active.set(i)"
          />
        }
        @if (empty()) {
          <text class="time-chart__empty" [attr.x]="left + plotWidth / 2" [attr.y]="top + plotHeight / 2" text-anchor="middle">
            No data in this range
          </text>
        }
      </svg>
      @if (tooltip(); as tip) {
        <fd-chart-tooltip
          class="time-chart__tooltip"
          [style.left.%]="tip.left"
          [style.transform]="tip.transform"
          [title]="tip.title"
          [lines]="tip.lines"
          [note]="tip.note"
          aria-live="polite"
        />
      }
    </div>
  `,
  styles: `
    :host {
      display: block;
    }
    .time-chart {
      position: relative;
    }
    .time-chart__svg {
      display: block;
      height: auto;
      overflow: visible;
      width: 100%;

      &:focus-visible {
        outline: 2px solid var(--fd-text-link);
        outline-offset: 2px;
      }
    }
    .time-chart__grid {
      stroke: var(--fd-border-muted);
      stroke-width: 1;
    }
    .time-chart__axis {
      fill: var(--fd-text-secondary);
      font-size: 10px;
    }
    .time-chart__empty {
      fill: var(--fd-text-secondary);
      font-size: 12px;
    }
    .time-chart__highlight {
      fill: var(--fd-bg-card-hover);
    }
    .time-chart__bar {
      stroke: var(--fd-bg-card);
      stroke-width: 1;
    }
    .time-chart__bar--live {
      fill-opacity: 0.55;
    }
    .time-chart__line {
      fill: none;
      stroke-linecap: round;
      stroke-linejoin: round;
      stroke-width: 2;
    }
    .time-chart__dot {
      stroke: var(--fd-bg-card);
      stroke-width: 1.5;
    }
    .time-chart__hit {
      fill: transparent;
    }
    .time-chart__tooltip {
      position: absolute;
      top: 0;
      z-index: 1;
    }
  `,
})
export class TimeChartComponent {
  readonly data = input.required<TimeChartData>();
  readonly kind = input.required<TimeChartKind>();
  readonly label = input.required<string>();

  protected readonly active = signal<number | null>(null);

  protected readonly viewBox = `0 0 ${WIDTH} ${HEIGHT}`;
  protected readonly left = LEFT;
  protected readonly right = WIDTH - RIGHT;
  protected readonly top = TOP;
  protected readonly height = HEIGHT;
  protected readonly plotHeight = PLOT_H;
  protected readonly plotWidth = PLOT_W;

  protected readonly slot = computed(() => PLOT_W / Math.max(1, this.data().points.length));

  protected readonly empty = computed(() => this.data().points.every((p) => p.values.every((v) => v === null)));

  private readonly yMax = computed(() => {
    const totals = this.data().points.map((p) =>
      this.kind() === 'stacked-bar'
        ? p.values.reduce<number>((sum, v) => sum + Math.max(0, v ?? 0), 0)
        : Math.max(0, ...p.values.map((v) => v ?? 0)),
    );
    const largest = Math.max(0, ...totals);
    return this.data().wholeNumbers ? niceCountMax(largest) : niceMax(largest);
  });

  protected readonly ticks = computed(() => {
    const max = this.yMax();
    return [0, max / 2, max].map((value) => ({ y: this.y(value), label: this.data().axisFormat(value) }));
  });

  protected readonly xLabels = computed(() => {
    const points = this.data().points;
    if (points.length === 0) {
      return [];
    }
    const picks = points.length < 3 ? [0, points.length - 1] : [0, Math.floor((points.length - 1) / 2), points.length - 1];
    return [...new Set(picks)].map((i, n, all) => ({
      x: n === 0 ? LEFT : n === all.length - 1 ? WIDTH - RIGHT : this.slotX(i) + this.slot() / 2,
      anchor: n === 0 ? 'start' : n === all.length - 1 ? 'end' : 'middle',
      text: formatBucketShort(points[i].start),
    }));
  });

  protected readonly segments = computed<Segment[]>(() => {
    const { points, series } = this.data();
    const slot = this.slot();
    const width = Math.max(1, slot * 0.7);
    const segments: Segment[] = [];
    points.forEach((point, i) => {
      let base = 0;
      point.values.forEach((value, s) => {
        if (value === null || value <= 0) {
          return;
        }
        const y0 = this.y(base);
        const y1 = this.y(base + value);
        segments.push({
          key: `${point.start}:${series[s].key}`,
          x: this.slotX(i) + (slot - width) / 2,
          y: y1,
          width,
          height: Math.max(0.5, y0 - y1),
          color: series[s].color,
          live: point.live,
        });
        base += value;
      });
    });
    return segments;
  });

  protected readonly lines = computed(() => {
    const { points, series } = this.data();
    return series.map((s, index) => {
      let path = '';
      const dots: { x: number; y: number }[] = [];
      points.forEach((point, i) => {
        const value = point.values[index];
        if (value === null) {
          return;
        }
        const x = this.slotX(i) + this.slot() / 2;
        const y = this.y(value);
        const previous = i > 0 ? points[i - 1].values[index] : null;
        const next = i < points.length - 1 ? points[i + 1].values[index] : null;
        path += `${previous === null ? 'M' : 'L'}${x.toFixed(1)},${y.toFixed(1)} `;
        if (previous === null && next === null) {
          dots.push({ x, y });
        }
      });
      return { key: s.key, color: s.color, path: path.trim(), dots };
    });
  });

  protected readonly tooltip = computed(() => {
    const index = this.active();
    const { points, series, bucket, format } = this.data();
    if (index === null || index >= points.length) {
      return null;
    }
    const point = points[index];
    const lines: TooltipLine[] = series.map((s, i) => ({
      value: point.values[i] === null ? NO_DATA_TEXT : format(point.values[i]!),
      name: s.label,
      color: s.color,
    }));
    if (this.kind() === 'stacked-bar') {
      lines.reverse();
    }
    const notes = [point.live ? 'So far' : null, point.unknown > 0 ? `${point.unknown} unknown` : null,
      point.smallSample ? 'Small sample' : null,
    ].filter(Boolean);
    const fraction = (index + 0.5) / points.length;
    const center = ((LEFT + (index + 0.5) * this.slot()) / WIDTH) * 100;
    return {
      title: formatBucket(point.start, bucket),
      lines,
      note: notes.length > 0 ? notes.join(' · ') : null,
      left: center,
      transform: fraction < 0.3 ? 'translateX(8px)' : fraction > 0.7 ? 'translateX(calc(-100% - 8px))' : 'translateX(-50%)',
    };
  });

  protected readonly ariaLabel = computed(
    () => `${this.label()}. Use the left and right arrow keys to read each ${this.data().bucket}.`,
  );

  protected slotX(index: number): number {
    return LEFT + index * this.slot();
  }

  protected onFocus(): void {
    if (this.active() === null && this.data().points.length > 0) {
      this.active.set(this.data().points.length - 1);
    }
  }

  protected onKey(event: KeyboardEvent): void {
    const count = this.data().points.length;
    if (count === 0) {
      return;
    }
    const current = this.active() ?? count - 1;
    const next: Record<string, number> = {
      ArrowLeft: Math.max(0, current - 1),
      ArrowRight: Math.min(count - 1, current + 1),
      Home: 0,
      End: count - 1,
    };
    if (event.key in next) {
      event.preventDefault();
      this.active.set(next[event.key]);
    } else if (event.key === 'Escape') {
      this.active.set(null);
    }
  }

  private y(value: number): number {
    return TOP + PLOT_H - (value / this.yMax()) * PLOT_H;
  }
}
