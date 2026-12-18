import { ChangeDetectionStrategy, Component, InputSignal, Signal, computed, input } from '@angular/core';
import { IssueDetail } from '../../issues/issue.model';
import { SideRowsComponent } from './side-rows';
import { SideRow, classificationRows } from './side-column.model';

let nextId = 0;

/** What kind of issue this is and who raised it; omitted when it has no rows. */
@Component({
  selector: 'fd-classification-group',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [SideRowsComponent],
  styleUrl: './side-group.scss',
  template: `
    @if (rows().length > 0) {
      <section [attr.aria-labelledby]="headingId">
        <h2 class="side-group__heading" [id]="headingId">Classification</h2>
        <fd-side-rows [rows]="rows()" />
      </section>
    }
  `,
})
export class ClassificationGroupComponent {
  readonly detail: InputSignal<IssueDetail | null> = input.required<IssueDetail | null>();

  protected readonly headingId = `side-classification-${nextId++}`;
  protected readonly rows: Signal<readonly SideRow[]> = computed(() => {
    const detail = this.detail();
    return detail === null ? [] : classificationRows(detail);
  });
}
