import { Component, computed, input } from '@angular/core';

@Component({
  selector: 'fd-skeleton',
  standalone: true,
  template: `
    <div class="skeleton" [class.skeleton--list]="variant() === 'list'" [class.skeleton--tile]="variant() === 'tile'" role="status" aria-busy="true">
      <span class="sr-only">{{ label() }}</span>
      @if (variant() === 'list') {
        @for (item of items(); track item) {
          <div class="skeleton__item" aria-hidden="true">
            <span class="skeleton__bar"></span>
            <span class="skeleton__bar"></span>
            <span class="skeleton__bar"></span>
          </div>
        }
      } @else {
        <div class="skeleton__tiles skeleton__tiles--small" aria-hidden="true">
          @for (item of items(); track item) {
            <div class="skeleton__tile"></div>
          }
        </div>
        @if (largeCount() > 0) {
          <div class="skeleton__tiles skeleton__tiles--large" aria-hidden="true">
            @for (item of largeItems(); track item) {
              <div class="skeleton__tile"></div>
            }
          </div>
        }
      }
    </div>
  `,
  styleUrl: './skeleton.scss',
})
export class SkeletonComponent {
  readonly label = input.required<string>();
  readonly variant = input<'list' | 'tile'>('list');
  readonly count = input(3);
  /** Large tiles below the small ones; used by the tile variant only. */
  readonly largeCount = input(0);

  protected readonly items = computed(() => Array.from({ length: this.count() }, (_, i) => i));
  protected readonly largeItems = computed(() => Array.from({ length: this.largeCount() }, (_, i) => i));
}
