import { ChangeDetectionStrategy, Component, InputSignal, Signal, computed, input } from '@angular/core';
import { IssueDetail, IssueSummary } from '../../issues/issue.model';
import { SideRowsComponent } from './side-rows';
import { SideRow, relationRows } from './side-column.model';

let nextId = 0;

/** The issues this one waits on; omitted when it waits on none. */
@Component({
  selector: 'fd-relations-group',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [SideRowsComponent],
  styleUrl: './side-group.scss',
  template: `
    @if (rows().length > 0) {
      <section [attr.aria-labelledby]="headingId">
        <h2 class="side-group__heading" [id]="headingId">Relations</h2>
        <fd-side-rows [rows]="rows()" />
      </section>
    }
  `,
})
export class RelationsGroupComponent {
  readonly detail: InputSignal<IssueDetail | null> = input.required<IssueDetail | null>();
  readonly summary: InputSignal<IssueSummary | null> = input<IssueSummary | null>(null);
  /** The loaded issue list, which maps an issue number to its Foundry page. */
  readonly knownIssues: InputSignal<readonly IssueSummary[]> = input<readonly IssueSummary[]>([]);

  protected readonly headingId = `side-relations-${nextId++}`;
  protected readonly rows: Signal<readonly SideRow[]> = computed(() => {
    const detail = this.detail();
    return detail === null ? [] : relationRows(detail, this.summary(), this.knownIssues());
  });
}
