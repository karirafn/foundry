import { ChangeDetectionStrategy, Component, InputSignal, input } from '@angular/core';

/** One Worker Slot as a small square: filled while it is held, outlined while it is not. */
@Component({
  selector: 'fd-slot-pip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="slot-pip" [class.slot-pip--filled]="filled()" aria-hidden="true"></span>`,
  styleUrl: './slot-pip.scss',
})
export class SlotPipComponent {
  readonly filled: InputSignal<boolean> = input<boolean>(false);
}
