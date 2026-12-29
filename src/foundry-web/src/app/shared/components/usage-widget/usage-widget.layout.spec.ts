import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { page } from 'vitest/browser';
import { UsageWidgetComponent } from './usage-widget';
import { UsageService } from '../../../core/services/usage.service';
import { UsageRefreshState, UsageSnapshot } from '../../../core/models/usage.model';
import { FakeConnectionGate, provideFakeConnectionGate } from '../../../core/testing/fake-connection-gate';

const snapshot: UsageSnapshot = {
  limits: [
    { kind: 'session', percent: 42, resetsAt: '2026-10-30T06:00:00Z', modelDisplayName: null, severity: 'normal', isActive: true },
    { kind: 'weekly_all', percent: 78, resetsAt: '2026-11-03T09:00:00Z', modelDisplayName: null, severity: 'warning', isActive: false },
  ],
  extraUsage: {
    isEnabled: true,
    monthlyLimit: 50000,
    usedCredits: 16568,
    utilization: null,
    currency: 'USD',
    percent: 33.136,
    severity: 'normal',
  },
  capturedAt: '2026-10-30T01:00:00Z',
  accountEmail: 'test@example.com',
  lastRefreshFailedAt: null,
  source: 'usageReport',
};

function render(gate = new FakeConnectionGate()): HTMLElement {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [UsageWidgetComponent],
    providers: [
      {
        provide: UsageService,
        useValue: { snapshot: signal(snapshot), refreshState: signal<UsageRefreshState>('idle'), refresh: () => {} },
      },
      provideFakeConnectionGate(gate),
    ],
  });
  const fixture = TestBed.createComponent(UsageWidgetComponent);
  document.body.appendChild(fixture.nativeElement);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function rect(root: ParentNode, selector: string, index = 0): DOMRect {
  return (root.querySelectorAll(selector)[index] as HTMLElement).getBoundingClientRect();
}

function fontSize(root: ParentNode, selector: string, index = 0): string {
  return getComputedStyle(root.querySelectorAll(selector)[index] as HTMLElement).fontSize;
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('usage widget layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  beforeEach(async () => page.viewport(1440, 800));
  afterEach(async () => {
    TestBed.resetTestingModule();
    await page.viewport(original.width, original.height);
  });

  it('is 32px high live', () => {
    const el = render();
    expect(rect(el, '.usage-widget__trigger').height).toBe(32);
  });

  it('is 32px high as the reconnect placeholder', () => {
    const gate = new FakeConnectionGate();
    gate.phase.set('reconnecting');
    const el = render(gate);
    expect(rect(el, '.usage-widget__box--placeholder').height).toBe(32);
  });

  it('sets the wide labels, percentages and credit amount at 0.6875rem', () => {
    const el = render();
    for (const selector of ['.usage-meter__label', '.usage-meter__percent', '.usage-widget__credits-amount']) {
      expect(fontSize(el, `.usage-widget__box ${selector}`)).toBe('11px');
    }
    expect(rect(el, '.usage-widget__inline .usage-meter__label').height).toBe(11);
  });

  it('keeps the box padding at 1px block', () => {
    const el = render();
    const style = getComputedStyle(el.querySelector('.usage-widget__trigger') as HTMLElement);
    expect([style.paddingTop, style.paddingBottom]).toEqual(['1px', '1px']);
  });

  it('puts 4px between the Session and Weekly rows', () => {
    const el = render();
    const first = rect(el, '.usage-widget__inline .usage-meter__label', 0);
    const second = rect(el, '.usage-widget__inline .usage-meter__label', 1);
    expect(second.top - first.bottom).toBe(4);
  });

  it('puts 4px between the credit amount row and the bar row', () => {
    const el = render();
    const head = rect(el, '.usage-widget__credits-head');
    const meter = rect(el, '.usage-widget__credits-meter');
    expect(meter.top - head.bottom).toBe(4);
  });

  it('leaves at least 3px between the rows and the box edges', () => {
    const el = render();
    const box = rect(el, '.usage-widget__trigger');
    const labels = el.querySelectorAll('.usage-widget__inline .usage-meter__label');
    const top = (labels[0] as HTMLElement).getBoundingClientRect().top - box.top;
    const bottom = box.bottom - (labels[1] as HTMLElement).getBoundingClientRect().bottom;
    expect(Math.min(top, bottom)).toBeGreaterThanOrEqual(3);
    const head = rect(el, '.usage-widget__credits-head');
    const meter = rect(el, '.usage-widget__credits-meter');
    expect(Math.min(head.top - box.top, box.bottom - meter.bottom)).toBeGreaterThanOrEqual(3);
  });

  it('keeps the collapsed figure and the popover text at 0.75rem', () => {
    const el = render();
    (el.querySelector('.usage-widget__trigger') as HTMLElement).click();
    expect(fontSize(el, '.usage-widget__collapsed .usage-meter__percent')).toBe('12px');
    expect(fontSize(document, '.usage-popover .usage-meter__percent')).toBe('12px');
  });
});
