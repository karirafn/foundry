import { WritableSignal, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { GlobalSettingsResponse, PausedHost } from '../../../../core/models/settings.model';
import { DispatchService } from '../../../../core/services/dispatch.service';
import { SettingsService } from '../../../../core/services/settings.service';
import { AuditView } from '../../board-state.service';
import { AuditPipelineItem } from '../../board.model';
import { AuditPipelineRowComponent } from './audit-pipeline-row';

const REQUESTED_AT = '2026-12-07T12:12:30Z';
const NOW = Date.parse(REQUESTED_AT) + 8 * 60_000;

const QUEUED: AuditView<AuditPipelineItem> = {
  band: 'pipeline',
  startedAt: REQUESTED_AT,
  sourceHost: 'gitlab.example.com',
  moved: false,
};

interface Options {
  readonly selfImprovementEnabled?: boolean;
  readonly dispatchPaused?: boolean;
  readonly pausedHosts?: readonly string[];
  readonly audit?: AuditView<AuditPipelineItem>;
}

function pausedHost(host: string): PausedHost {
  return { host, pausedAt: REQUESTED_AT, nextProbeAt: REQUESTED_AT, probeAttempts: 1 };
}

function setup(options: Options = {}) {
  TestBed.resetTestingModule();
  const settings: WritableSignal<GlobalSettingsResponse | null> = signal({
    selfImprovementEnabled: options.selfImprovementEnabled ?? true,
  } as GlobalSettingsResponse);
  TestBed.configureTestingModule({
    imports: [AuditPipelineRowComponent],
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: SettingsService, useValue: { settings } },
    ],
  });
  TestBed.inject(DispatchService).updateFromSettings({
    isDispatchPaused: options.dispatchPaused ?? false,
    usageLimitResetsAt: null,
    pausedHosts: (options.pausedHosts ?? []).map(pausedHost),
  } as unknown as GlobalSettingsResponse);
  const fixture = TestBed.createComponent(AuditPipelineRowComponent);
  fixture.componentRef.setInput('audit', options.audit ?? QUEUED);
  fixture.componentRef.setInput('now', NOW);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return {
    fixture,
    el,
    settings,
    button: el.querySelector('button')!,
    wait: () => el.querySelector('.audit-pipeline-row__wait')?.textContent?.trim(),
  };
}

describe('AuditPipelineRowComponent', () => {
  it('reads Audit after the queue, with no position', () => {
    // Act
    const { button, el } = setup();

    // Assert
    expect(button.textContent?.trim()).toBe('Audit · after the queue');
    expect(el.textContent).not.toContain('#');
  });

  it('waits for a free slot for the time since it was requested', () => {
    // Act
    const { wait } = setup();

    // Assert
    expect(wait()).toBe('Waiting for a free slot · 8m');
  });

  it('waits on Self-improvement being off', () => {
    // Act
    const { wait } = setup({ selfImprovementEnabled: false });

    // Assert
    expect(wait()).toBe('Waiting: Self-improvement is off');
  });

  it('waits on paused dispatch', () => {
    // Act
    const { wait } = setup({ dispatchPaused: true });

    // Assert
    expect(wait()).toBe('Waiting: Dispatch is paused');
  });

  it("waits on its source repository's paused host", () => {
    // Act
    const { wait } = setup({ pausedHosts: ['GitLab.example.com'] });

    // Assert
    expect(wait()).toBe('Waiting: GitLab.example.com is paused');
  });

  it('never waits on a paused host when it reads the packet only', () => {
    // Act
    const { wait } = setup({ pausedHosts: ['gitlab.example.com'], audit: { ...QUEUED, sourceHost: null } });

    // Assert
    expect(wait()).toBe('Waiting for a free slot · 8m');
  });

  it('updates live when Self-improvement is switched off', () => {
    // Arrange
    const { fixture, settings, wait } = setup();

    // Act
    settings.set({ selfImprovementEnabled: false } as GlobalSettingsResponse);
    fixture.detectChanges();

    // Assert
    expect(wait()).toBe('Waiting: Self-improvement is off');
  });

  it('opens the Suggestions tab when pressed', () => {
    // Arrange
    const { button } = setup();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);

    // Act
    button.click();

    // Assert
    expect(navigate).toHaveBeenCalledWith('/suggestions');
    expect(button.getAttribute('aria-label')).toBe('Audit, open Suggestions');
  });

  it('carries the audit view-transition name, so a claim glides it to In progress', () => {
    // Act
    const { fixture } = setup();

    // Assert
    const host = fixture.nativeElement as HTMLElement;
    expect(host.style.getPropertyValue('view-transition-name')).toBe('fd-card-audit');
  });

  it('fades in when it changed band without a glide', () => {
    // Act
    const { el } = setup({ audit: { ...QUEUED, moved: true } });

    // Assert
    expect(el.querySelector('.fd-board-moved')).not.toBeNull();
  });
});
