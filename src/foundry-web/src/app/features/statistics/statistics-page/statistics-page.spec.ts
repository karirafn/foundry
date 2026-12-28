import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { StatisticsPageComponent } from './statistics-page';
import { planRange } from '../statistics.model';
import { series } from '../testing/series.fixture';

const NOW = new Date('2026-12-11T15:30:00Z');

function setup() {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  TestBed.configureTestingModule({
    imports: [StatisticsPageComponent],
    providers: [provideHttpClient(), provideHttpClientTesting()],
  });
  const fixture = TestBed.createComponent(StatisticsPageComponent);
  const httpMock = TestBed.inject(HttpTestingController);
  fixture.detectChanges();
  return { fixture, httpMock, el: fixture.nativeElement as HTMLElement };
}

function expectSeries(httpMock: HttpTestingController, bucket = 'week'): TestRequest {
  return httpMock.expectOne((r) => r.url === '/api/statistics/series' && r.params.get('bucket') === bucket);
}

function weekly() {
  const plan = planRange('12w', NOW);
  return {
    bucket: 'week',
    series: [
      series('workers.cost.by_role.implement', [
        { start: plan.previous![0], value: 10 },
        { start: plan.range[0], value: 9 },
        { start: plan.range[11], value: 3, live: true, unknownCount: 2 },
      ]),
      series('workers.cost.by_role.review', [{ start: plan.range[11], value: 1, live: true }]),
    ],
  };
}

describe('StatisticsPageComponent', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    vi.useRealTimers();
  });

  it('reads 12 weekly buckets and the 12 before them by default, every figure in one request', () => {
    // Arrange
    const { httpMock } = setup();

    // Act
    const request = expectSeries(httpMock);

    // Assert
    const plan = planRange('12w', NOW);
    expect(request.request.params.get('bucket')).toBe('week');
    expect(request.request.params.get('from')).toBe(plan.from.toISOString());
    expect(request.request.params.get('to')).toBe(NOW.toISOString());
    expect(request.request.params.get('ids')).toContain('workers.cost.by_role.*');
    expect(request.request.params.get('ids')).toContain('improvement.cost_per_completed_issue');
    request.flush({ bucket: 'week', series: [] });
  });

  it('shows the four headline tiles with the range total and its change', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();

    // Act
    expectSeries(httpMock).flush(weekly());
    await fixture.whenStable();

    // Assert
    const tiles = Array.from(el.querySelectorAll('fd-kpi-tile'));
    expect(tiles.map((t) => t.querySelector('.kpi-tile__label')?.textContent?.trim())).toEqual([
      'Cost',
      'Issues finished',
      'First-push checks pass rate',
      'Run failure rate',
    ]);
    expect(tiles[0].querySelector('.kpi-tile__value')?.textContent?.trim()).toBe('$13.00');
    expect(tiles[0].querySelector('.kpi-tile__change--bad')?.textContent).toContain('+30%');
    expect(tiles[1].querySelector('.kpi-tile__value')?.textContent?.trim()).toBe('no data');
  });

  it('captions the bucket and the comparison, and switches to daily buckets for 4 weeks', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();
    expectSeries(httpMock).flush(weekly());
    await fixture.whenStable();
    expect(el.querySelector('.range-filter__caption')?.textContent?.trim()).toBe('Weekly · vs the 12 weeks before');

    // Act
    (el.querySelector('input[value="4w"]') as HTMLInputElement).click();
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('.range-filter__caption')?.textContent?.trim()).toBe('Daily · vs the 4 weeks before');
    expectSeries(httpMock, 'day').flush({ bucket: 'day', series: [] });
    expectSeries(httpMock, 'week').flush({ bucket: 'week', series: [] });
  });

  it('reads the percentile figures only at weekly buckets for the daily range', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();
    expectSeries(httpMock).flush(weekly());
    await fixture.whenStable();

    // Act
    (el.querySelector('input[value="4w"]') as HTMLInputElement).click();
    await fixture.whenStable();

    // Assert
    const daily = expectSeries(httpMock, 'day');
    const weeklyRequest = expectSeries(httpMock, 'week');
    expect(daily.request.params.get('ids')!.split(',')).not.toContain('issues.start_to_finish.*');
    expect(daily.request.params.get('ids')!.split(',')).toContain('workers.slot_use');
    expect(weeklyRequest.request.params.get('ids')!.split(',')).toEqual([
      'issues.start_to_finish.*',
      'improvement.ready_wait.unpaused.p90.*',
      'workers.phases.*',
      'improvement.pull_request_size.p50',
      'improvement.pull_request_size.p90',
    ]);
    daily.flush({ bucket: 'day', series: [] });
    weeklyRequest.flush({ bucket: 'week', series: [] });
  });

  it('keeps the previous charts, dimmed, while a range reloads', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();
    expectSeries(httpMock).flush(weekly());
    await fixture.whenStable();

    // Act
    (el.querySelector('input[value="26w"]') as HTMLInputElement).click();
    await fixture.whenStable();

    // Assert
    const body = el.querySelector('.statistics-page__body');
    expect(body?.classList).toContain('statistics-page__body--stale');
    expect(body?.getAttribute('aria-busy')).toBe('true');
    expect(el.querySelectorAll('fd-kpi-tile')).toHaveLength(4);
    expectSeries(httpMock).flush({ bucket: 'week', series: [] });
    await fixture.whenStable();
    expect(el.querySelector('.statistics-page__body--stale')).toBeNull();
  });

  it('shows a labelled tile skeleton, not visible text, on the first load', () => {
    // Arrange / Act
    const { fixture, httpMock, el } = setup();
    fixture.detectChanges();

    // Assert
    const status = el.querySelector('fd-skeleton [role="status"]')!;
    expect(status.getAttribute('aria-busy')).toBe('true');
    expect(status.querySelector('.sr-only')?.textContent).toBe('Loading statistics…');
    expect(status.querySelectorAll('.skeleton__tiles--small .skeleton__tile').length).toBe(4);
    expect(status.querySelectorAll('.skeleton__tiles--large .skeleton__tile').length).toBe(3);
    expectSeries(httpMock).flush({ bucket: 'week', series: [] });
  });

  it('offers a retry when the figures cannot be read', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();
    expectSeries(httpMock).flush('boom', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    // Act
    (el.querySelector('fd-load-error button') as HTMLButtonElement).click();

    // Assert
    expect(el.querySelector('[role="alert"]')?.textContent).toContain("Couldn't load statistics.");
    expectSeries(httpMock).flush({ bucket: 'week', series: [] });
  });

  it('lists every role at a hovered bucket with the value first, and notes the open bucket and its unknown count', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();
    expectSeries(httpMock).flush(weekly());
    await fixture.whenStable();
    const hits = el.querySelectorAll('fd-chart-card')[0].querySelectorAll('.time-chart__hit');

    // Act
    hits[hits.length - 1].dispatchEvent(new MouseEvent('mouseenter'));
    await fixture.whenStable();

    // Assert
    const tooltip = el.querySelector('fd-chart-tooltip')!;
    const lines = Array.from(tooltip.querySelectorAll('.chart-tooltip__line')).map((line) => [
      line.querySelector('.chart-tooltip__value')?.textContent?.trim(),
      line.querySelector('.chart-tooltip__name')?.textContent?.trim(),
    ]);
    expect(lines).toEqual([
      ['no data', 'Audit'],
      ['no data', 'Post-mortem'],
      ['$1.00', 'Review'],
      ['$3.00', 'Implement'],
      ['no data', 'Triage'],
    ]);
    expect(tooltip.querySelector('.chart-tooltip__note')?.textContent).toBe('So far · 2 unknown');
  });

  it('moves the tooltip through buckets with the arrow keys', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();
    expectSeries(httpMock).flush(weekly());
    await fixture.whenStable();
    const svg = el.querySelector('.time-chart__svg')!;

    // Act
    svg.dispatchEvent(new FocusEvent('focus'));
    svg.dispatchEvent(new KeyboardEvent('keydown', { key: 'Home' }));
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('.chart-tooltip__title')?.textContent).toBe('Week of Sep 21');
  });

  it('shows a legend only for a chart with two or more series', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();

    // Act
    expectSeries(httpMock).flush(weekly());
    await fixture.whenStable();

    // Assert
    const cards = Array.from(el.querySelectorAll('fd-chart-card'));
    expect(cards[0].querySelector('.chart-card__legend')).not.toBeNull();
    expect(cards[1].querySelector('.chart-card__legend')).toBeNull();
  });

  it('swaps a chart for its table with the Table toggle', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();
    expectSeries(httpMock).flush(weekly());
    await fixture.whenStable();
    const card = el.querySelector('fd-chart-card')!;
    const toggle = card.querySelector('.chart-card__toggle') as HTMLButtonElement;

    // Act
    toggle.click();
    await fixture.whenStable();

    // Assert
    expect(toggle.getAttribute('aria-pressed')).toBe('true');
    expect(card.querySelector('fd-time-chart')).toBeNull();
    const lastRow = Array.from(card.querySelectorAll('tbody tr')).at(-1)!;
    expect(lastRow.querySelector('th')?.textContent?.trim()).toBe('Week of Dec 7 (so far)');
  });
  it('places the Reliability section after Quality with five chart cards and the dead-letters tile', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();

    // Act
    expectSeries(httpMock).flush({ bucket: 'week', series: [] });
    await fixture.whenStable();

    // Assert
    const headings = Array.from(el.querySelectorAll('h2')).map((h) => h.textContent?.trim().split(/\s/)[0]);
    expect(headings).toEqual(['Spend', 'Flow', 'Quality', 'Reliability']);
    const section = el.querySelector('fd-reliability-section')!;
    expect(Array.from(section.querySelectorAll('.chart-card__title')).map((t) => t.textContent?.trim())).toEqual([
      'Run failure rate',
      'Failures by category',
      'Failures by role',
      'Dispatch paused time by reason',
      'Runs with a failed tool call',
    ]);
    expect(section.querySelector('fd-dead-letters-tile .dead-letters-tile__label')?.textContent?.trim()).toBe(
      'Outbox dead letters',
    );
  });

  it('requests the Reliability figures with the page', () => {
    // Arrange
    const { httpMock } = setup();

    // Act
    const request = expectSeries(httpMock);

    // Assert
    expect(request.request.params.get('ids')!.split(',')).toEqual(
      expect.arrayContaining([
        'workers.failure_rate',
        'workers.failures.*',
        'workers.verdicts.*',
        'workers.dispatch_paused_hours.by_reason.*',
        'workers.tool_errors.runs_with_failed_call.all',
        'improvement.outbox_dead_letters',
      ]),
    );
    request.flush({ bucket: 'week', series: [] });
  });

  it('shows an empty state in the category and role cards when no run failed in the range', async () => {
    // Arrange
    const { fixture, httpMock, el } = setup();

    // Act
    expectSeries(httpMock).flush({ bucket: 'week', series: [] });
    await fixture.whenStable();

    // Assert
    const empty = Array.from(el.querySelectorAll('fd-reliability-section .ranked-bar-chart__empty')).map((e) =>
      e.textContent?.trim(),
    );
    expect(empty).toEqual(['No failed runs in this range', 'No failed runs in this range']);
  });

  async function deadLettersTile(count: number): Promise<Element> {
    const plan = planRange('12w', NOW);
    const { fixture, httpMock, el } = setup();
    expectSeries(httpMock).flush({
      bucket: 'week',
      series: [series('improvement.outbox_dead_letters', [{ start: plan.range[11], value: count, live: true }])],
    });
    await fixture.whenStable();
    return el.querySelector('fd-dead-letters-tile')!;
  }

  it('shows dead letters above 0 in the warning tone with an icon and a label', async () => {
    // Act
    const tile = await deadLettersTile(3);

    // Assert
    expect(tile.querySelector('.dead-letters-tile__value')?.textContent?.trim()).toBe('3');
    const status = tile.querySelector('.dead-letters-tile__status--warning')!;
    expect(status.querySelector('[aria-hidden="true"]')?.textContent?.trim()).toBe('⚠');
    expect(status.textContent).toContain('dead letters');
  });

  it('shows no dead letters without a direction colour', async () => {
    // Act
    const tile = await deadLettersTile(0);

    // Assert
    expect(tile.querySelector('.dead-letters-tile__value')?.textContent?.trim()).toBe('0');
    expect(tile.querySelector('.dead-letters-tile__status--warning')).toBeNull();
    expect(tile.querySelector('.dead-letters-tile__status--neutral')?.textContent?.trim()).toBe('No dead letters');
  });
});
