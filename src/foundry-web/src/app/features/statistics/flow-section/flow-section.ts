import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { ChartCardComponent } from '../chart-card/chart-card';
import { FlowCards } from '../flow.model';
import { RankedBarChartComponent } from '../ranked-bar-chart/ranked-bar-chart';
import { TimeChartComponent } from '../time-chart/time-chart';

/** How fast work moves: issues finished, start to finish, waits, slot use and run phases. */
@Component({
  selector: 'fd-flow-section',
  imports: [ChartCardComponent, TimeChartComponent, RankedBarChartComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="statistics-section" aria-labelledby="flow-heading">
      <h2 id="flow-heading" class="statistics-section__heading">
        Flow <span class="statistics-section__caption">while Foundry was running</span>
      </h2>
      <div class="statistics-section__grid">
        <fd-chart-card
          heading="Issues finished"
          subtitle="Merged or closed; higher is better"
          [legend]="cards().finished.series"
          [table]="cards().finishedTable"
        >
          <fd-time-chart kind="stacked-bar" label="Issues finished" [data]="cards().finished" />
        </fd-chart-card>
        <fd-chart-card
          heading="Start to finish"
          subtitle="Weekly percentiles; lower is better"
          [legend]="cards().startToFinish.series"
          [table]="cards().startToFinishTable"
        >
          <fd-time-chart kind="line" label="Start to finish" [data]="cards().startToFinish" />
        </fd-chart-card>
        <fd-chart-card
          heading="Wait for a slot by queue"
          [subtitle]="cards().waitByQueueSubtitle"
          [table]="cards().waitByQueueTable"
        >
          <fd-ranked-bar-chart label="Wait for a slot" [data]="cards().waitByQueue" />
        </fd-chart-card>
        <fd-chart-card heading="Slot use" subtitle="Higher is better" [table]="cards().slotUseTable">
          <fd-time-chart kind="line" label="Slot use" [data]="cards().slotUse" />
        </fd-chart-card>
        <fd-chart-card heading="Run phases" [subtitle]="cards().runPhasesSubtitle" [table]="cards().runPhasesTable">
          <fd-ranked-bar-chart label="Run phase" [data]="cards().runPhases" />
        </fd-chart-card>
      </div>
    </section>
  `,
  styleUrl: '../statistics-section.scss',
})
export class FlowSectionComponent {
  readonly cards = input.required<FlowCards>();
}
