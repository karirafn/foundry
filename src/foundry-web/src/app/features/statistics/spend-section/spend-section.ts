import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { ChartCardComponent } from '../chart-card/chart-card';
import { RankedBarChartComponent } from '../ranked-bar-chart/ranked-bar-chart';
import { SpendCards } from '../spend.model';
import { TimeChartComponent } from '../time-chart/time-chart';

/** What Foundry costs: by role over time, per finished issue, by run kind and by repository. */
@Component({
  selector: 'fd-spend-section',
  imports: [ChartCardComponent, TimeChartComponent, RankedBarChartComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="statistics-section" aria-labelledby="spend-heading">
      <h2 id="spend-heading" class="statistics-section__heading">Spend</h2>
      <div class="statistics-section__grid">
        <fd-chart-card
          heading="Cost by role"
          subtitle="Stacked by the role that ran"
          [legend]="cards().costByRole.series"
          [table]="cards().costByRoleTable"
        >
          <fd-time-chart kind="stacked-bar" label="Cost by role" [data]="cards().costByRole" />
        </fd-chart-card>
        <fd-chart-card
          heading="Cost per finished issue"
          subtitle="Lower is better"
          [legend]="cards().costPerIssue.series"
          [table]="cards().costPerIssueTable"
        >
          <fd-time-chart kind="line" label="Cost per finished issue" [data]="cards().costPerIssue" />
        </fd-chart-card>
        <fd-chart-card heading="Cost by run kind" subtitle="Over the range" [table]="cards().costByKindTable">
          <fd-ranked-bar-chart label="Cost" [data]="cards().costByKind" />
        </fd-chart-card>
        <fd-chart-card heading="Cost by repository" subtitle="Over the range" [table]="cards().costByRepositoryTable">
          <fd-ranked-bar-chart label="Cost" [data]="cards().costByRepository" />
        </fd-chart-card>
      </div>
    </section>
  `,
  styleUrl: '../statistics-section.scss',
})
export class SpendSectionComponent {
  readonly cards = input.required<SpendCards>();
}
