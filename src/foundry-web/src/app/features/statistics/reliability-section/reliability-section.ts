import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { ChartCardComponent } from '../chart-card/chart-card';
import { DeadLettersTileComponent } from '../dead-letters-tile/dead-letters-tile';
import { RankedBarChartComponent } from '../ranked-bar-chart/ranked-bar-chart';
import { ReliabilityCards } from '../reliability.model';
import { TimeChartComponent } from '../time-chart/time-chart';

/** What breaks: failed runs by category and role, dispatch pauses, failed tool calls and dead letters. */
@Component({
  selector: 'fd-reliability-section',
  imports: [ChartCardComponent, TimeChartComponent, RankedBarChartComponent, DeadLettersTileComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="statistics-section" aria-labelledby="reliability-heading">
      <h2 id="reliability-heading" class="statistics-section__heading">Reliability</h2>
      <div class="statistics-section__grid">
        <fd-chart-card heading="Run failure rate" subtitle="Every role; lower is better" [table]="cards().failureRateTable">
          <fd-time-chart kind="line" label="Run failure rate" [data]="cards().failureRate" />
        </fd-chart-card>
        <fd-chart-card
          heading="Failures by category"
          subtitle="Failed runs over the range, every role"
          [table]="cards().failuresByCategoryTable"
        >
          <fd-ranked-bar-chart
            label="Failed runs"
            emptyText="No failed runs in this range"
            [data]="cards().failuresByCategory"
          />
        </fd-chart-card>
        <fd-chart-card
          heading="Failures by role"
          subtitle="Share of the role's runs that failed; lower is better"
          [table]="cards().failuresByRoleTable"
        >
          <fd-ranked-bar-chart label="Failed share" emptyText="No failed runs in this range" [data]="cards().failuresByRole" />
        </fd-chart-card>
        <fd-chart-card
          heading="Dispatch paused time by reason"
          subtitle="Hours while Foundry was running; lower is better"
          [legend]="cards().pausedHours.series"
          [table]="cards().pausedHoursTable"
        >
          <fd-time-chart kind="stacked-bar" label="Dispatch paused time by reason" [data]="cards().pausedHours" />
        </fd-chart-card>
        <fd-chart-card
          heading="Runs with a failed tool call"
          subtitle="Share of runs with a transcript; lower is better"
          [table]="cards().toolErrorsTable"
        >
          <fd-time-chart kind="line" label="Runs with a failed tool call" [data]="cards().toolErrors" />
        </fd-chart-card>
        <fd-dead-letters-tile [deadLetters]="cards().deadLetters" />
      </div>
    </section>
  `,
  styleUrl: '../statistics-section.scss',
})
export class ReliabilitySectionComponent {
  readonly cards = input.required<ReliabilityCards>();
}
