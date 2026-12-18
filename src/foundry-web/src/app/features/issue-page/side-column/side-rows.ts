import { ChangeDetectionStrategy, Component, InputSignal, input } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { SafeHrefPipe } from '../../../shared/pipes/safe-href.pipe';
import { RevertedFilesComponent } from '../../issues/reverted-files/reverted-files';
import { SideRow } from './side-column.model';

/** A side-column group's rows as a `dt`/`dd` list. */
@Component({
  selector: 'fd-side-rows',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, RouterLink, SafeHrefPipe, RevertedFilesComponent],
  templateUrl: './side-rows.html',
  styleUrl: './side-group.scss',
})
export class SideRowsComponent {
  readonly rows: InputSignal<readonly SideRow[]> = input.required<readonly SideRow[]>();
  /** The label of a `Link` row, which names the provider's own term for the pull request. */
  readonly linkLabel: InputSignal<string> = input<string>('');
}
