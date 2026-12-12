import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { page } from 'vitest/browser';
import { StatisticsPageComponent } from './statistics-page/statistics-page';
import { planRange } from './statistics.model';
import { series } from './testing/series.fixture';

const ROLES = ['triage', 'implement', 'review', 'postmortem', 'retrospective', 'unknown'];
const LONG_SLUG = `acme-corporation-with-a-long-name/${'very-long-repository-name-'.repeat(3)}api`;

function response() {
  const plan = planRange('12w', new Date());
  const weeks = [...plan.previous!, ...plan.range];
  return {
    bucket: 'week',
    series: [
      ...ROLES.map((role, r) =>
        series(
          `workers.cost.by_role.${role}`,
          weeks.map((start, i) => ({ start, value: i === 3 ? null : (r + 1) * 12.5 + i, live: i === weeks.length - 1 })),
        ),
      ),
      series('improvement.cost_per_completed_issue', weeks.map((start, i) => ({ start, value: 40 + i, denominator: 2 }))),
      ...['issue', 'revision', 'continuation', 'none'].map((kind, k) =>
        series(`workers.cost.by_kind.${kind}`, [{ start: plan.range[0], value: 100 - k * 20 }]),
      ),
      series('workers.cost.by_repository.r1', [{ start: plan.range[0], value: 1234.5 }], {
        repositoryId: 'r1',
        repositorySlug: LONG_SLUG,
      }),
      series('workers.cost.by_repository.r2', [{ start: plan.range[0], value: 10 }], {
        repositoryId: 'r2',
        repositorySlug: 'acme/api',
      }),
      series('issues.completed.by_outcome.merged', weeks.map((start, i) => ({ start, value: i })), { direction: 'higher' }),
      series('issues.completed.by_outcome.closed', weeks.map((start, i) => ({ start, value: i })), { direction: 'higher' }),
      series('issues.start_to_finish.p50', weeks.map((start, i) => ({ start, value: 3600 + i * 600, denominator: 3 }))),
      series('issues.start_to_finish.p90', weeks.map((start, i) => ({ start, value: 9000 + i * 600, denominator: 3 }))),
      ...['triage', 'implement', 'review'].map((q, i) =>
        series(`improvement.ready_wait.unpaused.p90.${q}`, weeks.map((start) => ({ start, value: 300 * (i + 1), denominator: 2 }))),
      ),
      series('workers.slot_use', weeks.map((start, i) => ({ start, value: 0.3 + i / 100, denominator: 1 }))),
      series('workers.phases.claim.p50', weeks.map((start) => ({ start, value: 20, denominator: 2 }))),
      series('workers.phases.agent.p50.implement', weeks.map((start) => ({ start, value: 1800, denominator: 2 }))),
      series('workers.failure_rate', weeks.map((start, i) => ({ start, value: i % 3, denominator: 10 }))),
      ...['verdict_invalid', 'worker_bootstrap_failed_after_a_very_long_category_token', 'non_zero_exit', 'container_error',
        'package_restore_failed', 'provider_error', 'credits_exhausted', 'eighth_category'].map((category, c) =>
        series(`workers.failures.implement.${category}`, [{ start: plan.range[0], value: 9 - c, denominator: 60 }]),
      ),
      ...ROLES.slice(0, 5).map((role) =>
        series(`workers.verdicts.${role}.done`, weeks.map((start) => ({ start, value: 5, denominator: 6 }))),
      ),
      ...['operator', 'usage_limit', 'host', 'package_proxy'].map((reason, r) =>
        series(`workers.dispatch_paused_hours.by_reason.${reason}`, weeks.map((start, i) => ({ start, value: (i % 4) * (r + 1) }))),
      ),
      series('workers.tool_errors.runs_with_failed_call.all', weeks.map((start, i) => ({ start, value: i % 5, denominator: 20 }))),
      series('improvement.outbox_dead_letters', [{ start: plan.range[11], value: 12345, live: true }]),
    ],
  };
}

function overflowing(host: HTMLElement): string[] {
  const box = host.getBoundingClientRect();
  return Array.from(host.querySelectorAll<HTMLElement>('*'))
    .filter((el) => el.getClientRects().length > 0)
    .filter((el) => {
      const r = el.getBoundingClientRect();
      return r.width > 0 && (r.left < box.left - 0.5 || r.right > box.right + 0.5);
    })
    .map((el) => String(el.className || el.tagName));
}

function columns(cards: HTMLElement[]): number {
  return new Set(cards.map((card) => Math.round(card.getBoundingClientRect().left))).size;
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('statistics page layout', () => {
  let original: { width: number; height: number };

  beforeEach(() => {
    original = { width: window.innerWidth, height: window.innerHeight };
  });

  afterEach(async () => page.viewport(original.width, original.height));

  async function render(width: number): Promise<HTMLElement> {
    await page.viewport(width, 900);
    TestBed.configureTestingModule({
      imports: [StatisticsPageComponent],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(StatisticsPageComponent);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController)
      .expectOne((r) => r.url === '/api/statistics/series')
      .flush(response());
    await fixture.whenStable();
    const host = fixture.nativeElement as HTMLElement;
    host.style.display = 'block';
    host.style.width = `${width}px`;
    return host;
  }

  it('lays the filter row, KPI row and Spend cards out at 1366px without horizontal overflow', async () => {
    // Act
    const host = await render(1366);

    // Assert
    const cards = Array.from(host.querySelectorAll<HTMLElement>('fd-spend-section fd-chart-card'));
    const tiles = Array.from(host.querySelectorAll<HTMLElement>('fd-kpi-tile'));
    expect(cards).toHaveLength(4);
    expect(columns(cards)).toBe(3);
    expect(columns(tiles)).toBe(4);
    expect(host.querySelector('fd-range-filter')!.getBoundingClientRect().height).toBeLessThan(60);
    expect(host.scrollWidth).toBe(host.clientWidth);
    expect(overflowing(host)).toEqual([]);
  });

  it('lays the Flow cards out in three columns at 1366px without overflow', async () => {
    // Act
    const host = await render(1366);

    // Assert
    const cards = Array.from(host.querySelectorAll<HTMLElement>('fd-flow-section fd-chart-card'));
    expect(cards).toHaveLength(5);
    expect(columns(cards)).toBe(3);
    expect(host.scrollWidth).toBe(host.clientWidth);
    expect(overflowing(host)).toEqual([]);
  });

  it.each([1366, 360])('lays the Reliability cards and the dead-letters tile out at %ipx without overflow', async (width) => {
    // Act
    const host = await render(width);

    // Assert
    const cells = Array.from(host.querySelectorAll<HTMLElement>('fd-reliability-section .statistics-section__grid > *'));
    expect(cells).toHaveLength(6);
    expect(columns(cells)).toBe(width >= 1200 ? 3 : 1);
    expect(host.querySelectorAll('fd-reliability-section .ranked-bar-chart__row').length).toBeGreaterThanOrEqual(9);
    expect(host.scrollWidth).toBe(host.clientWidth);
    expect(overflowing(host)).toEqual([]);
  });

  it.each([
    [900, 2],
    [360, 1],
  ])('collapses the cards to fewer columns at %ipx without overflow', async (width, expected) => {
    // Act
    const host = await render(width);

    // Assert
    const cards = Array.from(host.querySelectorAll<HTMLElement>('fd-spend-section fd-chart-card'));
    expect(columns(cards)).toBe(expected);
    expect(host.scrollWidth).toBe(host.clientWidth);
    expect(overflowing(host)).toEqual([]);
  });

  it('keeps a long repository slug inside its bar row', async () => {
    // Act
    const host = await render(1366);

    // Assert
    const row = host.querySelector<HTMLElement>('fd-spend-section fd-chart-card:nth-child(4) .ranked-bar-chart__row')!;
    const label = row.querySelector<HTMLElement>('.ranked-bar-chart__label')!;
    expect(label.textContent?.trim()).toBe(LONG_SLUG);
    expect(label.getBoundingClientRect().right).toBeLessThanOrEqual(row.getBoundingClientRect().right);
    expect(label.scrollWidth).toBeGreaterThan(label.clientWidth);
  });
});
