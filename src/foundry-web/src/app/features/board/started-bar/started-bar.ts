import {
  ChangeDetectionStrategy,
  Component,
  InputSignal,
  Signal,
  computed,
  input,
} from '@angular/core';

/**
 * A segmented bar of how many of the board's live issues have started: Needs you and Started
 * count as started, Queue does not. The segments are decorative; the text carries the numbers.
 */
@Component({
  selector: 'fd-started-bar',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './started-bar.html',
  styleUrl: './started-bar.scss',
})
export class StartedBarComponent {
  readonly needs: InputSignal<number> = input.required<number>();
  readonly started: InputSignal<number> = input.required<number>();
  readonly queue: InputSignal<number> = input.required<number>();

  protected readonly startedCount: Signal<number> = computed(() => this.needs() + this.started());
  protected readonly total: Signal<number> = computed(() => this.startedCount() + this.queue());
  protected readonly needsText: Signal<string> = computed(() => {
    const n = this.needs();
    return n === 0 ? '' : `, ${n} ${n === 1 ? 'needs' : 'need'} you`;
  });
}
