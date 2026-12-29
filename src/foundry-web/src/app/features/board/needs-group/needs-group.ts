import {
  ChangeDetectionStrategy,
  Component,
  InputSignal,
  Signal,
  computed,
  input,
} from '@angular/core';
import { DatePipe } from '@angular/common';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { formatWaiting } from '../../../shared/utils/format-waiting';
import { BoardBandComponent } from '../board-band/board-band';
import { BoardRowComponent } from '../board-row/board-row';
import { ItemView } from '../board-state.service';
import { NeedsItem, RepoAlert, countWords } from '../board.model';
import { RowActionComponent } from '../board-row/row-action/row-action';
import { RepoAlertComponent } from './repo-alert/repo-alert';

/**
 * The first band: repositories that hold issues, then every issue that needs a person, as board
 * rows in the order the board model gives. The page hides the band when empty.
 */
@Component({
  selector: 'fd-needs-group',
  imports: [
    BoardBandComponent,
    BoardRowComponent,
    DatePipe,
    LifecycleBarComponent,
    RepoAlertComponent,
    RowActionComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './needs-group.html',
  styleUrl: './needs-group.scss',
})
export class NeedsGroupComponent {
  readonly alerts: InputSignal<readonly RepoAlert[]> = input.required<readonly RepoAlert[]>();
  readonly items: InputSignal<readonly ItemView<NeedsItem>[]> =
    input.required<readonly ItemView<NeedsItem>[]>();
  readonly now: InputSignal<number> = input.required<number>();

  protected readonly count: Signal<number> = computed(
    () => this.alerts().length + this.items().filter((i) => i.phase === 'live').length,
  );
  protected readonly countText: Signal<string> = computed(
    () => `, ${countWords(this.count(), 'item')}`,
  );

  protected holdsText(item: NeedsItem): string {
    return `Holds up ${countWords(item.holdsUp, 'issue')}`;
  }

  protected waiting(item: NeedsItem): string {
    return formatWaiting(this.now() - Date.parse(item.issue.enteredStateAt));
  }
}
