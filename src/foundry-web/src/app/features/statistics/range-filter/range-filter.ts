import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { RANGE_PRESETS, RangePreset } from '../statistics.model';

let nextId = 0;

/** The page's one filter: the range presets as a radio group, with a caption naming the bucket and the comparison. */
@Component({
  selector: 'fd-range-filter',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="range-filter__group" role="radiogroup" aria-label="Range">
      @for (preset of presets; track preset.value) {
        <label class="range-filter__option" [class.range-filter__option--checked]="preset.value === value()">
          <input
            class="range-filter__radio"
            type="radio"
            [name]="name"
            [value]="preset.value"
            [checked]="preset.value === value()"
            (change)="changed.emit(preset.value)"
          />
          {{ preset.label }}
        </label>
      }
    </div>
    <p class="range-filter__caption">{{ caption() }}</p>
  `,
  styles: `
    :host {
      align-items: center;
      display: flex;
      flex-wrap: wrap;
      gap: var(--fd-spacing-sm) var(--fd-spacing-lg);
    }
    .range-filter__group {
      border: 1px solid var(--fd-border-control);
      border-radius: var(--fd-radius-sm);
      display: inline-flex;
      overflow: hidden;
    }
    .range-filter__option {
      align-items: center;
      color: var(--fd-text-secondary);
      cursor: pointer;
      display: inline-flex;
      font-size: 0.8125rem;
      font-weight: 600;
      min-height: 32px;
      padding: 0 var(--fd-spacing-md);
      position: relative;

      & + & {
        border-inline-start: 1px solid var(--fd-border-control);
      }

      &:has(:focus-visible) {
        outline: 2px solid var(--fd-text-link);
        outline-offset: -2px;
      }

      @media (any-pointer: coarse) {
        min-height: 44px;
      }
    }
    .range-filter__option--checked {
      background: var(--fd-bg-card-hover);
      color: var(--fd-text-primary);
      box-shadow: inset 0 -2px 0 var(--fd-nav-indicator);
    }
    .range-filter__radio {
      height: 1px;
      opacity: 0;
      position: absolute;
      width: 1px;
    }
    .range-filter__caption {
      color: var(--fd-text-secondary);
      font-size: 0.8125rem;
      margin: 0;
    }
  `,
})
export class RangeFilterComponent {
  readonly value = input.required<RangePreset>();
  readonly caption = input.required<string>();
  readonly changed = output<RangePreset>();

  protected readonly presets = RANGE_PRESETS;
  protected readonly name = `statistics-range-${nextId++}`;
}
