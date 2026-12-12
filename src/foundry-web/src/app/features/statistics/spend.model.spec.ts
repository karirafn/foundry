import { buildSpendCards } from './spend.model';
import { SeriesSet, planRange } from './statistics.model';
import { series } from './testing/series.fixture';

const NOW = new Date('2026-12-11T15:30:00Z');
const plan = planRange('12w', NOW);
const [first, second] = plan.range;
const last = plan.range[11];

function cards(wire: ReturnType<typeof series>[]) {
  return buildSpendCards(SeriesSet.fromResponse({ bucket: 'week', series: wire }), plan.range, 'week');
}

describe('buildSpendCards', () => {
  it('stacks cost by role in the fixed role order, labelling the retrospective Audit and folding other keys last', () => {
    // Act
    const { costByRole } = cards([
      series('workers.cost.by_role.unknown', [{ start: first, value: 1 }]),
      series('workers.cost.by_role.retrospective', [{ start: first, value: 2 }]),
      series('workers.cost.by_role.implement', [{ start: first, value: 3, unknownCount: 2 }]),
    ]);

    // Assert
    expect(costByRole.series.map((s) => [s.label, s.color])).toEqual([
      ['Triage', 'var(--fd-series-1)'],
      ['Implement', 'var(--fd-series-2)'],
      ['Review', 'var(--fd-series-3)'],
      ['Post-mortem', 'var(--fd-series-4)'],
      ['Audit', 'var(--fd-series-5)'],
      ['Other', 'var(--fd-graphic-muted)'],
    ]);
    expect(costByRole.points[0].values).toEqual([null, 3, null, null, 2, 1]);
    expect(costByRole.points[0].unknown).toBe(2);
  });

  it('marks the last bucket of the range as the open one', () => {
    // Act
    const { costByRole, costByRoleTable } = cards([series('workers.cost.by_role.implement', [{ start: last, value: 1 }])]);

    // Assert
    expect(costByRole.points.map((p) => p.live)).toEqual([...Array(11).fill(false), true]);
    expect(costByRoleTable.rows[11].label).toBe('Week of Dec 7 (so far)');
  });

  it('plots cost per finished issue as value over denominator, a gap when no issue finished', () => {
    // Act
    const { costPerIssue, costPerIssueTable } = cards([
      series('improvement.cost_per_completed_issue', [
        { start: first, value: 30, denominator: 4 },
        { start: second, value: 12, denominator: 0 },
      ]),
    ]);

    // Assert
    expect(costPerIssue.points.slice(0, 3).map((p) => p.values[0])).toEqual([7.5, null, null]);
    expect(costPerIssueTable.columns).toEqual(['Cost per issue', 'Issues finished']);
    expect(costPerIssueTable.rows[0].cells).toEqual(['$7.50', '4']);
    expect(costPerIssueTable.rows[2].cells).toEqual(['no data', 'no data']);
  });

  it('ranks run kinds by range cost and adds their tokens and turns to the table', () => {
    // Act
    const { costByKind, costByKindTable } = cards([
      series('workers.cost.by_kind.issue', [{ start: first, value: 2 }, { start: second, value: 2 }]),
      series('workers.cost.by_kind.revision', [{ start: first, value: 5, unknownCount: 1 }]),
      series('workers.cost.by_kind.continuation', [{ start: first, noData: true }]),
      series('workers.tokens.cache_read.by_kind.revision', [{ start: first, value: 4_200_000 }]),
      series('workers.turns.by_kind.revision', [{ start: first, value: 40 }]),
    ]);

    // Assert
    expect(costByKind.bars.map((b) => [b.label, b.value])).toEqual([
      ['Revision', 5],
      ['Issue', 4],
    ]);
    expect(costByKindTable.columns).toEqual(['Cost', 'Cache-read tokens', 'Turns']);
    expect(costByKindTable.rows[0]).toEqual({ label: 'Revision', cells: ['$5.00 · 1 unknown', '4.2M', '40'] });
    expect(costByKindTable.rows[1].cells).toEqual(['$4.00', 'no data', 'no data']);
  });

  it('labels a repository bar by its slug, or by its id when the slug is unknown', () => {
    // Act
    const { costByRepository, costByRepositoryTable } = cards([
      series('workers.cost.by_repository.r1', [{ start: first, value: 1 }], { repositoryId: 'r1', repositorySlug: 'acme/api' }),
      series('workers.cost.by_repository.r2', [{ start: first, value: 3 }], { repositoryId: 'r2' }),
    ]);

    // Assert
    expect(costByRepository.bars.map((b) => b.label)).toEqual(['r2', 'acme/api']);
    expect(costByRepositoryTable.columns).toEqual(['Cost']);
  });

  it('lists each role cost, the total and the token and turn totals per bucket in the time table', () => {
    // Act
    const { costByRoleTable } = cards([
      series('workers.cost.by_role.implement', [{ start: first, value: 3, unknownCount: 1 }]),
      series('workers.cost.by_role.review', [{ start: first, value: 1 }]),
      series('workers.tokens.output.by_role.review', [{ start: first, value: 1500 }]),
      series('workers.turns.by_role.implement', [{ start: first, value: 12 }]),
    ]);

    // Assert
    expect(costByRoleTable.columns).toEqual([
      'Triage', 'Implement', 'Review', 'Post-mortem', 'Audit', 'Total cost', 'Output tokens', 'Turns',
    ]);
    expect(costByRoleTable.rows[0].cells).toEqual([
      'no data', '$3.00', '$1.00', 'no data', 'no data', '$4.00 · 1 unknown', '1.5K', '12',
    ]);
  });
});
