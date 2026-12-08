import { Component, input, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Subject, of } from 'rxjs';
import { page } from 'vitest/browser';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { WorkerRunService } from '../../workers/worker-run.service';
import { RetrospectiveSchedule } from './audit-schedule.model';
import { AuditScheduleService } from './audit-schedule.service';
import { AuditStripComponent } from './audit-strip';

const LONG_CATEGORY = `provider_unavailable_${'Supercalifragilistic'.repeat(5)}`;

const SCHEDULE: RetrospectiveSchedule = {
  lastAuditAt: '2026-11-30T08:00:00Z',
  running: false,
  nextDueAt: '2026-12-07T08:00:00Z',
  issuesFinishedSince: 12,
  waitingForQuietQueue: true,
  lastAudit: {
    status: 'failed',
    workerRunId: 'run-1',
    startedAt: '2026-11-30T08:00:00Z',
    claimedAt: null,
    runStartedAt: null,
    sourceHost: null,
    sourceUnavailableReason: null,
    endedAt: '2026-11-30T08:40:00Z',
    result: 'failed',
    failureCategory: LONG_CATEGORY,
    counts: null,
  },
};

@Component({
  selector: 'fd-audit-strip-layout-host',
  imports: [AuditStripComponent],
  template: `<div [style.width.px]="width()" style="padding: 24px"><fd-audit-strip /></div>`,
})
class HostComponent {
  readonly width = input.required<number>();
}

function render(width: number): HTMLElement {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      { provide: AuditScheduleService, useValue: { schedule: () => of(SCHEDULE), runNow: () => new Subject() } },
      { provide: SettingsService, useValue: { settings: signal({ selfImprovementEnabled: false }) } },
      { provide: WorkerRunService, useValue: { getLog: () => of('line') } },
      { provide: WorkerSignalRService, useValue: { roleRuns: signal([]) } },
    ],
  });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentRef.setInput('width', width);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function luminance(rgb: string): number {
  const [r, g, b] = (rgb.match(/[\d.]+/g) ?? []).slice(0, 3).map((v) => {
    const c = Number(v) / 255;
    return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrast(foreground: Element, background: Element): number {
  const a = luminance(getComputedStyle(foreground).color);
  const b = luminance(getComputedStyle(background).backgroundColor);
  return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('audit strip layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it.each([360, 1280])('fits a long failure category in the strip at %ipx without scrolling', async (width) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render(width);

    // Assert
    const strip = el.querySelector<HTMLElement>('.audit-strip')!;
    expect(strip.scrollWidth).toBeLessThanOrEqual(strip.clientWidth);
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
  });

  it.each([360, 1280])('gives Run audit now a target of at least 44px at %ipx', async (width) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render(width);

    // Assert
    const button = el.querySelector<HTMLElement>('.audit-strip__run')!.getBoundingClientRect();
    expect(button.height).toBeGreaterThanOrEqual(44);
    expect(button.width).toBeGreaterThanOrEqual(44);
  });

  it('keeps every line of text at AA contrast on the strip', async () => {
    // Act
    const el = render(1280);

    // Assert
    const strip = el.querySelector('.audit-strip')!;
    for (const selector of ['.audit-strip__heading', '.audit-strip__last', '.audit-strip__due',
      '.audit-strip__waiting', '.audit-strip__hint', '.transcript-link']) {
      expect(contrast(el.querySelector(selector)!, strip), selector).toBeGreaterThanOrEqual(4.5);
    }
  });
});
