import { buildQualityCards } from './quality.model';
import { SeriesSet, planRange, weeklyRange } from './statistics.model';
import { series } from './testing/series.fixture';

const NOW = new Date('2026-12-11T15:30:00Z');
const plan = planRange('12w', NOW);
const [first, second, third] = plan.range;

function cards(wire: ReturnType<typeof series>[]) {
  const set = SeriesSet.fromResponse({ bucket: 'week', series: wire });
  return buildQualityCards(set, plan.range, 'week', { set, range: plan.range });
}

describe('buildQualityCards', () => {
  it('plots each bucket as value over denominator, marks a small sample and leaves gaps', () => {
    const { checksPass, checksPassTable } = cards([
      series('issues.checks_pass.first_push', [
        { start: first, value: 3, denominator: 4 },
        { start: second, value: 9, denominator: 10 },
        { start: third, value: 0, denominator: 0 },
      ]),
    ]);

    expect(checksPass.points[0].values).toEqual([0.75]);
    expect(checksPass.points[0].smallSample).toBe(true);
    expect(checksPass.points[1].values).toEqual([0.9]);
    expect(checksPass.points[1].smallSample).toBe(false);
    expect(checksPass.points[2].values).toEqual([null]);
    expect(checksPass.points[2].smallSample).toBe(false);
    expect(checksPassTable.rows[0].cells).toEqual(['75.0%', '4']);
    expect(checksPassTable.rows[3].cells).toEqual(['no data', 'no data']);
  });

  it('plots feedback after approval and bug-fix follow-ups from their own series', () => {
    const { feedbackAfterApproval, bugFixFollowUp } = cards([
      series('improvement.feedback_after_approval.all', [{ start: first, value: 1, denominator: 10 }]),
      series('improvement.bug_fix_follow_up.all', [{ start: first, value: 2, denominator: 8 }]),
    ]);

    expect(feedbackAfterApproval.points[0].values).toEqual([0.1]);
    expect(bugFixFollowUp.points[0].values).toEqual([0.25]);
  });

  it('reads PR size p50 and p90 from the weekly set and shows no data, never 0', () => {
    const daily = planRange('4w', NOW);
    const weeks = weeklyRange(daily.range);
    const weekly = SeriesSet.fromResponse({
      bucket: 'week',
      series: [
        series('improvement.pull_request_size.p50', [{ start: weeks[0], value: 120, denominator: 7 }]),
        series('improvement.pull_request_size.p90', [{ start: weeks[0], value: 900, denominator: 7 }]),
      ],
    });
    const { prSize, prSizeTable } = buildQualityCards(SeriesSet.fromResponse({ bucket: 'day', series: [] }), daily.range, 'day', {
      set: weekly,
      range: weeks,
    });

    expect(prSize.points[0].values).toEqual([120, 900]);
    expect(prSizeTable.columns).toEqual(['p50', 'p90', 'Pull requests']);
    expect(prSizeTable.rows[0].cells).toEqual(['120', '900', '7']);
    expect(prSizeTable.rows[1].cells[0]).toBe('no data');
  });

  it('weights the share across the range per repository, ranks it and labels bars with the slug', () => {
    const { checksPassByRepository, checksPassByRepositoryTable } = cards([
      series('issues.checks_pass.first_push', [{ start: first, value: 5, denominator: 10 }]),
      series(
        'issues.checks_pass.first_push.r1',
        [
          { start: first, value: 1, denominator: 2 },
          { start: second, value: 3, denominator: 4 },
        ],
        { repositoryId: 'r1', repositorySlug: 'acme/web' },
      ),
      series('issues.checks_pass.first_push.r2', [{ start: first, value: 9, denominator: 10 }], {
        repositoryId: 'r2',
        repositorySlug: 'acme/api',
      }),
      series('issues.checks_pass.first_push.r3', [{ start: first, noData: true }], { repositoryId: 'r3' }),
    ]);

    expect(checksPassByRepository.bars.map((b) => [b.label, b.value, b.smallSample])).toEqual([
      ['acme/api', 0.9, false],
      ['acme/web', 4 / 6, false],
    ]);
    expect(checksPassByRepositoryTable.rows.map((r) => r.cells)).toEqual([
      ['90.0%', '10'],
      ['66.7%', '6'],
    ]);
  });

  it('marks a repository bar over fewer than 5 outcomes as a small sample', () => {
    const { noTestLines } = cards([
      series('improvement.no_test_lines.r1', [{ start: first, value: 1, denominator: 3 }], {
        repositoryId: 'r1',
        repositorySlug: 'acme/web',
      }),
    ]);

    expect(noTestLines.bars[0].smallSample).toBe(true);
  });
});
