import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { LoadErrorComponent } from '../../../shared/components/load-error/load-error';
import { SkeletonComponent } from '../../../shared/components/skeleton/skeleton';
import { Subscription, forkJoin, of } from 'rxjs';
import { KpiTileComponent } from '../kpi-tile/kpi-tile';
import { buildKpis } from '../kpi.model';
import { RangeFilterComponent } from '../range-filter/range-filter';
import { buildQualityCards } from '../quality.model';
import { QualitySectionComponent } from '../quality-section/quality-section';
import { buildFlowCards } from '../flow.model';
import { FlowSectionComponent } from '../flow-section/flow-section';
import { buildReliabilityCards } from '../reliability.model';
import { ReliabilitySectionComponent } from '../reliability-section/reliability-section';
import { buildSpendCards } from '../spend.model';
import { SpendSectionComponent } from '../spend-section/spend-section';
import {
  DEFAULT_RANGE,
  RangePlan,
  RangePreset,
  SeriesSet,
  planRange,
  rangeCaption,
  trimLeadingEmpty,
  weeklyRange,
} from '../statistics.model';
import { StatisticsService } from '../statistics.service';

interface Loaded {
  readonly plan: RangePlan;
  readonly set: SeriesSet;
  /** The percentile figures at weekly buckets; the page's own set when it already buckets by week. */
  readonly weekly: SeriesSet;
}

/**
 * How Foundry is doing across every repository: headline figures with their change against the previous range, then
 * one section of charts per question. A range change keeps the previous render, dimmed, until the new one arrives.
 */
@Component({
  selector: 'fd-statistics-page',
  imports: [
    LoadErrorComponent,
    SkeletonComponent,
    RangeFilterComponent,
    KpiTileComponent,
    SpendSectionComponent,
    FlowSectionComponent,
    QualitySectionComponent,
    ReliabilitySectionComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './statistics-page.html',
  styleUrl: './statistics-page.scss',
})
export class StatisticsPageComponent implements OnInit {
  private readonly _service = inject(StatisticsService);
  private _request: Subscription | null = null;

  protected readonly range = signal<RangePreset>(DEFAULT_RANGE);
  protected readonly loading = signal(true);
  protected readonly failed = signal(false);
  private readonly _loaded = signal<Loaded | null>(null);

  protected readonly caption = computed(() => rangeCaption(planRange(this.range(), new Date())));

  protected readonly view = computed(() => {
    const loaded = this._loaded();
    if (loaded === null) {
      return null;
    }
    const { plan, set, weekly } = loaded;
    const range = plan.previous === null ? trimLeadingEmpty(set.series, plan.range) : plan.range;
    return {
      comparison: plan.previous !== null,
      kpis: buildKpis(set, plan, range),
      spend: buildSpendCards(set, range, plan.bucket),
      flow: buildFlowCards(set, range, plan.bucket, {
        set: weekly,
        range: plan.bucket === 'week' ? range : weeklyRange(range),
      }),
      quality: buildQualityCards(set, range, plan.bucket, {
        set: weekly,
        range: plan.bucket === 'week' ? range : weeklyRange(range),
      }),
      reliability: buildReliabilityCards(set, range, plan.bucket),
    };
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => this._request?.unsubscribe());
  }

  ngOnInit(): void {
    this.load();
  }

  protected select(preset: RangePreset): void {
    if (preset === this.range()) {
      return;
    }
    this.range.set(preset);
    this.load();
  }

  protected load(): void {
    this._request?.unsubscribe();
    const plan = planRange(this.range(), new Date());
    this.loading.set(true);
    this.failed.set(false);
    this._request = forkJoin({
      set: this._service.series(plan),
      weekly: plan.bucket === 'week' ? of(null) : this._service.weeklySeries(plan),
    }).subscribe({
      next: ({ set, weekly }) => {
        this._loaded.set({ plan, set, weekly: weekly ?? set });
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
        this.failed.set(true);
      },
    });
  }
}
