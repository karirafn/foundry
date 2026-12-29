import { ComponentFixture, TestBed } from '@angular/core/testing';
import { TimeChartData, niceCountMax } from '../chart.model';
import { TimeChartComponent } from './time-chart';

function chart(totals: (number | null)[], wholeNumbers: boolean): TimeChartData {
  return {
    bucket: 'week',
    series: [{ key: 'a', label: 'A', color: 'var(--fd-series-1)' }],
    points: totals.map((v, i) => ({ start: Date.UTC(2026, 0, 5 + i * 7), values: [v], unknown: 0, live: false })),
    format: (v) => `${v}`,
    axisFormat: (v) => new Intl.NumberFormat('en', { maximumFractionDigits: 0 }).format(v),
    wholeNumbers,
  };
}

function render(data: TimeChartData): HTMLElement {
  const fixture: ComponentFixture<TimeChartComponent> = TestBed.createComponent(TimeChartComponent);
  fixture.componentRef.setInput('data', data);
  fixture.componentRef.setInput('kind', 'stacked-bar');
  fixture.componentRef.setInput('label', 'Finished issues');
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function yLabels(el: HTMLElement): string[] {
  const all = Array.from(el.querySelectorAll('svg text.time-chart__axis')).map((t) => t.textContent?.trim() ?? '');
  return all.slice(0, 3);
}

describe('niceCountMax', () => {
  const cases: [number, number][] = [[0, 2], [1, 2], [3, 4], [5, 6], [9, 10], [10, 10], [11, 20], [45, 60]];
  for (const [total, expected] of cases) {
    it(`rounds ${total} up to ${expected}`, () => {
      expect(niceCountMax(total)).toBe(expected);
    });
  }
});

describe('TimeChartComponent y axis', () => {
  beforeEach(() => TestBed.configureTestingModule({ imports: [TimeChartComponent] }));

  it('labels a count chart with a maximum of 5 as 0, 3, 6', () => {
    expect(yLabels(render(chart([5], true)))).toEqual(['0', '3', '6']);
  });

  it('keeps niceMax for a chart that is not counts', () => {
    expect(yLabels(render(chart([5], false)))).toEqual(['0', '3', '5']);
  });

  it('draws no y-axis labels and keeps the no-data text for an empty chart', () => {
    const el = render(chart([null, null], true));
    expect(el.querySelectorAll('svg text.time-chart__axis').length).toBe(2);
    expect(el.textContent).toContain('No data in this range');
  });

  it('runs 0, 1, 2 when every total is zero', () => {
    expect(yLabels(render(chart([0], true)))).toEqual(['0', '1', '2']);
  });

  for (const max of [2, 4, 6, 10, 20, 40, 60, 100]) {
    it(`shows no label twice for a count maximum of ${max}`, () => {
      const labels = yLabels(render(chart([max], true)));
      expect(new Set(labels).size).toBe(3);
    });
  }
});
