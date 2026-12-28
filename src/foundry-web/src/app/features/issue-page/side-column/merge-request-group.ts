import { ChangeDetectionStrategy, Component, InputSignal, Signal, computed, input } from '@angular/core';
import { IssueDetail, IssueSummary } from '../../issues/issue.model';
import { WorkerRunDetail } from '../../workers/worker-run.model';
import { providerTerminology } from '../../../shared/utils/provider.util';
import { SideRowsComponent } from './side-rows';
import { SideRow, mergeRequestRows } from './side-column.model';

let nextId = 0;

/** The pull or merge request, in the provider's own term; omitted when it has no rows. */
@Component({
  selector: 'fd-merge-request-group',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [SideRowsComponent],
  styleUrl: './side-group.scss',
  template: `
    @if (rows().length > 0) {
      <section [attr.aria-labelledby]="headingId">
        <h2 class="side-group__heading" [id]="headingId">{{ terms().pullRequest }}</h2>
        <fd-side-rows [rows]="rows()" [linkLabel]="'View ' + terms().pullRequest.toLowerCase()" />
      </section>
    }
  `,
})
export class MergeRequestGroupComponent {
  readonly detail: InputSignal<IssueDetail | null> = input.required<IssueDetail | null>();
  readonly run: InputSignal<WorkerRunDetail | null> = input<WorkerRunDetail | null>(null);
  readonly summary: InputSignal<IssueSummary | null> = input<IssueSummary | null>(null);

  protected readonly headingId = `side-merge-request-${nextId++}`;
  protected readonly terms = computed(() => providerTerminology(this.summary()?.providerType ?? ''));
  protected readonly rows: Signal<readonly SideRow[]> = computed(() => {
    const detail = this.detail();
    return detail === null ? [] : mergeRequestRows(detail, this.run(), this.summary());
  });
}
