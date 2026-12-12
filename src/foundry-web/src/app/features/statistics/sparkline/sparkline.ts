import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

/** A small line of a figure per bucket, without axes; a null value is a gap. Decorative: the tile states the figure. */
@Component({
  selector: 'fd-sparkline',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <svg class="sparkline" viewBox="0 0 100 24" preserveAspectRatio="none" aria-hidden="true">
      <path class="sparkline__line" [attr.d]="path()" vector-effect="non-scaling-stroke" />
    </svg>
  `,
  styles: `
    :host {
      display: block;
    }
    .sparkline {
      display: block;
      height: 28px;
      overflow: visible;
      width: 100%;
    }
    .sparkline__line {
      fill: none;
      stroke: var(--fd-series-1);
      stroke-linecap: round;
      stroke-linejoin: round;
      stroke-width: 1.5;
    }
  `,
})
export class SparklineComponent {
  readonly values = input.required<readonly (number | null)[]>();

  protected readonly path = computed(() => {
    const values = this.values();
    const known = values.filter((v): v is number => v !== null);
    if (known.length === 0) {
      return '';
    }
    const min = Math.min(...known);
    const span = Math.max(...known) - min || 1;
    const step = values.length > 1 ? 100 / (values.length - 1) : 0;
    let path = '';
    let drawing = false;
    values.forEach((value, i) => {
      if (value === null) {
        drawing = false;
        return;
      }
      const x = (i * step).toFixed(2);
      const y = (22 - ((value - min) / span) * 20).toFixed(2);
      // A lone point is drawn as a short tick so it stays visible.
      const lone = !drawing && (i === values.length - 1 || values[i + 1] === null);
      path += `${drawing ? 'L' : 'M'}${x},${y} ${lone ? `l0.01,0 ` : ''}`;
      drawing = true;
    });
    return path.trim();
  });
}
