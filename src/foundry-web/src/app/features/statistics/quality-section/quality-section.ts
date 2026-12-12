import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { ChartCardComponent } from '../chart-card/chart-card';
import { QualityCards } from '../quality.model';
import { RankedBarChartComponent } from '../ranked-bar-chart/ranked-bar-chart';
import { TimeChartComponent } from '../time-chart/time-chart';

/** Whether Foundry's output is good: checks, feedback after approval, follow-ups, PR size and per-repository shares. */
@Component({
  selector: 'fd-quality-section',
  imports: [ChartCardComponent, TimeChartComponent, RankedBarChartComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="statistics-section" aria-labelledby="quality-heading">
      <h2 id="quality-heading" class="statistics-section__heading">Quality</h2>
      <div class="statistics-section__grid">
        <fd-chart-card heading="First-push checks pass rate" subtitle="Higher is better" [table]="cards().checksPassTable">
          <fd-time-chart kind="line" label="First-push checks pass rate" [data]="cards().checksPass" />
        </fd-chart-card>
        <fd-chart-card heading="Feedback after approval" subtitle="Lower is better" [table]="cards().feedbackAfterApprovalTable">
          <fd-time-chart kind="line" label="Feedback after approval" [data]="cards().feedbackAfterApproval" />
        </fd-chart-card>
        <fd-chart-card heading="Bug-fix follow-ups" subtitle="Lower is better" [table]="cards().bugFixFollowUpTable">
          <fd-time-chart kind="line" label="Bug-fix follow-ups" [data]="cards().bugFixFollowUp" />
        </fd-chart-card>
        <fd-chart-card
          heading="PR size"
          subtitle="Weekly percentiles, in lines; lower is better"
          [legend]="cards().prSize.series"
          [table]="cards().prSizeTable"
        >
          <fd-time-chart kind="line" label="PR size" [data]="cards().prSize" />
        </fd-chart-card>
        <fd-chart-card
          heading="Checks pass rate by repository"
          subtitle="Share over the range, higher is better"
          [table]="cards().checksPassByRepositoryTable"
        >
          <fd-ranked-bar-chart label="Checks pass rate" [data]="cards().checksPassByRepository" />
        </fd-chart-card>
        <fd-chart-card
          heading="No-test-lines share by repository"
          subtitle="Share over the range, lower is better"
          [table]="cards().noTestLinesTable"
        >
          <fd-ranked-bar-chart label="No-test-lines share" [data]="cards().noTestLines" />
        </fd-chart-card>
      </div>
    </section>
  `,
  styleUrl: '../statistics-section.scss',
})
export class QualitySectionComponent {
  readonly cards = input.required<QualityCards>();
}
