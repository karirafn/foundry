import { buildKpis } from './kpi.model';
import { SeriesSet, planRange } from './statistics.model';
import { series } from './testing/series.fixture';

const NOW = new Date('2026-12-11T15:30:00Z');

function kpis(wire: ReturnType<typeof series>[], preset: '12w' | 'all' = '12w') {
  const plan = planRange(preset, NOW);
  return { plan, kpis: buildKpis(SeriesSet.fromResponse({ bucket: 'week', series: wire }), plan, plan.range) };
}

describe('buildKpis', () => {
  it('totals cost across roles and compares it with the previous range in percent', () => {
    // Arrange
    const plan = planRange('12w', NOW);
    const wire = [
      series('workers.cost.by_role.implement', [
        { start: plan.previous![0], value: 10 },
        { start: plan.range[0], value: 9 },
      ]),
      series('workers.cost.by_role.review', [{ start: plan.range[11], value: 3, live: true }]),
    ];

    // Act
    const [cost] = kpis(wire).kpis;

    // Assert
    expect(cost.label).toBe('Cost');
    expect(cost.value).toBe('$12.00');
    expect(cost.change).toEqual({ text: '+20%', tone: 'bad', rising: true });
    expect(cost.sparkline[0]).toBe(9);
    expect(cost.sparkline[11]).toBe(3);
    expect(cost.sparkline[5]).toBeNull();
  });

  it('colours a rising count good when higher is better', () => {
    // Arrange
    const plan = planRange('12w', NOW);
    const wire = [
      series('issues.completed.by_outcome.merged', [
        { start: plan.previous![3], value: 4 },
        { start: plan.range[3], value: 5 },
      ], { direction: 'higher' }),
    ];

    // Act
    const finished = kpis(wire).kpis[1];

    // Assert
    expect(finished.value).toBe('5');
    expect(finished.change).toEqual({ text: '+25%', tone: 'good', rising: true });
  });

  it('weights a rate by its denominators and states its change in percentage points', () => {
    // Arrange
    const plan = planRange('12w', NOW);
    const wire = [
      series('workers.failure_rate', [
        { start: plan.previous![0], value: 1, denominator: 10 },
        { start: plan.range[0], value: 1, denominator: 4 },
        { start: plan.range[1], value: 0, denominator: 4 },
      ]),
    ];

    // Act
    const failure = kpis(wire).kpis[3];

    // Assert
    expect(failure.value).toBe('12.5%');
    expect(failure.change).toEqual({ text: '+2.5 pp', tone: 'bad', rising: true });
    expect(failure.sparkline.slice(0, 2)).toEqual([0.25, 0]);
  });

  it('hides the change when the previous range has no data', () => {
    // Arrange
    const plan = planRange('12w', NOW);
    const wire = [series('issues.checks_pass.first_push', [{ start: plan.range[0], value: 3, denominator: 4 }], { direction: 'higher' })];

    // Act
    const pass = kpis(wire).kpis[2];

    // Assert
    expect(pass.value).toBe('75.0%');
    expect(pass.change).toBeNull();
  });

  it('hides the change when the previous total is 0', () => {
    // Arrange
    const plan = planRange('12w', NOW);
    const wire = [
      series('workers.cost.by_role.implement', [
        { start: plan.previous![0], value: 0 },
        { start: plan.range[0], value: 4 },
      ]),
    ];

    // Act
    const [cost] = kpis(wire).kpis;

    // Assert
    expect(cost.change).toBeNull();
  });

  it('shows no change for All', () => {
    // Arrange
    const plan = planRange('all', NOW);
    const wire = [series('workers.cost.by_role.implement', [{ start: plan.range[0], value: 4 }])];

    // Act
    const [cost] = kpis(wire, 'all').kpis;

    // Assert
    expect(cost.value).toBe('$4.00');
    expect(cost.change).toBeNull();
  });

  it('reads no data, never zero, when the range has none', () => {
    // Act
    const all = kpis([]).kpis;

    // Assert
    expect(all.map((k) => k.value)).toEqual(['no data', 'no data', 'no data', 'no data']);
  });

  it('leaves a change neutral for an entry with no direction', () => {
    // Arrange
    const plan = planRange('12w', NOW);
    const wire = [
      series('issues.completed.by_outcome.closed', [
        { start: plan.previous![0], value: 2 },
        { start: plan.range[0], value: 1 },
      ], { direction: 'none' }),
    ];

    // Act
    const finished = kpis(wire).kpis[1];

    // Assert
    expect(finished.change).toEqual({ text: '−50%', tone: 'neutral', rising: false });
  });
});
