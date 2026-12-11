import {
  ChangeDetectionStrategy,
  Component,
  InputSignal,
  OutputEmitterRef,
  Signal,
  WritableSignal,
  computed,
  input,
  output,
  signal,
} from '@angular/core';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { RunKindTagComponent } from '../../../shared/components/run-kind-tag/run-kind-tag';
import { AuditRowComponent } from '../audit-row/audit-row';
import { BoardBandComponent } from '../board-band/board-band';
import { BoardRowComponent } from '../board-row/board-row';
import { AuditView, ItemView } from '../board-state.service';
import { AuditQueueItem, CardOpened, QueueItem, rowMarker } from '../board.model';

/** Rows shown before Show all. */
export const PIPELINE_PREVIEW = 10;

/**
 * Every issue not yet started, as one list: dispatch order, then issues waiting on blockers, then a
 * requested audit.
 */
@Component({
  selector: 'fd-queue-group',
  imports: [
    AuditRowComponent,
    BoardBandComponent,
    BoardRowComponent,
    LifecycleBarComponent,
    RunKindTagComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './queue-group.html',
  styleUrl: './queue-group.scss',
})
export class QueueGroupComponent {
  readonly items: InputSignal<readonly ItemView<QueueItem>[]> =
    input.required<readonly ItemView<QueueItem>[]>();
  /** A requested audit; it waits after every issue and is never cut by Show all. */
  readonly audit: InputSignal<AuditView<AuditQueueItem> | null> =
    input<AuditView<AuditQueueItem> | null>(null);
  /** The board's shared clock. */
  readonly now: InputSignal<number> = input.required<number>();
  /** The last queue-order reconcile failed, so positions may be out of date. */
  readonly orderStale: InputSignal<boolean> = input<boolean>(false);
  readonly open: OutputEmitterRef<CardOpened> = output<CardOpened>();

  protected readonly preview = PIPELINE_PREVIEW;
  // Not persisted: the full list is a look, not a setting.
  protected readonly showAll: WritableSignal<boolean> = signal(false);

  protected readonly queued: Signal<number> = computed(
    () => this.items().length + (this.audit() === null ? 0 : 1),
  );

  protected readonly shown: Signal<readonly ItemView<QueueItem>[]> = computed(() =>
    this.showAll() ? this.items() : this.items().slice(0, PIPELINE_PREVIEW),
  );

  protected isNext(item: QueueItem): boolean {
    return item.slot.kind === 'position' && item.slot.position === 1;
  }

  protected marker(item: QueueItem): string {
    return rowMarker(item, this.now());
  }
}
