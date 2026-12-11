import { WritableSignal, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { GlobalSettingsResponse, PausedHost } from '../../../core/models/settings.model';
import { DispatchService } from '../../../core/services/dispatch.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { SettingsService } from '../../../core/services/settings.service';
import { AgentActivity } from '../../../core/models/agent-activity.model';
import { AuditView } from '../board-state.service';
import { AuditQueueItem } from '../board.model';
import { AuditRowComponent } from './audit-row';

const REQUESTED_AT = '2026-12-07T12:12:30Z';
const NOW = Date.parse(REQUESTED_AT) + 8 * 60_000;

const QUEUED: AuditView<AuditQueueItem> = {
  band: 'queue',
  startedAt: REQUESTED_AT,
  sourceHost: 'gitlab.example.com',
  moved: false,
};

function runningActivity(): AgentActivity {
  return {
    workerRunId: 'run-audit',
    issueId: null,
    role: 'retrospective',
    createdAt: REQUESTED_AT,
    lastEventAt: '2026-12-07T12:14:00Z',
    tasks: [],
    currentTask: null,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: null },
    backgroundTasks: [],
  };
}

interface Options {
  readonly selfImprovementEnabled?: boolean;
  readonly dispatchPaused?: boolean;
  readonly pausedHosts?: readonly string[];
  readonly audit?: AuditView;
  readonly activity?: AgentActivity;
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
    imports: [AuditRowComponent],
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: SettingsService, useValue: { settings } },
      { provide: WorkerSignalRService, useValue: { agentActivityForRun: () => options.activity ?? null } },
    ],
  });
  TestBed.inject(DispatchService).updateFromSettings({
    isDispatchPaused: options.dispatchPaused ?? false,
    usageLimitResetsAt: null,
    pausedHosts: (options.pausedHosts ?? []).map(pausedHost),
  } as unknown as GlobalSettingsResponse);
  const fixture = TestBed.createComponent(AuditRowComponent);
  fixture.componentRef.setInput('audit', options.audit ?? QUEUED);
  fixture.componentRef.setInput('now', NOW);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return {
    fixture,
    el,
    settings,
    button: el.querySelector('button')!,
    wait: () => el.querySelector('.board-row__marker')?.textContent?.trim(),
  };
}

describe('AuditRowComponent', () => {
  it('reads Audit with an outlined slot pip and the audit tag while it waits', () => {
    // Act
    const { button, el } = setup();

    // Assert
    expect(button.textContent?.trim()).toBe('Audit');
    expect(el.querySelector('.audit-row__tag')?.textContent).toContain('audit');
    expect(el.querySelectorAll('.slot-pip')).toHaveLength(1);
    expect(el.querySelectorAll('.slot-pip--filled')).toHaveLength(0);
    expect(el.querySelector('.board-row__repo')?.textContent?.trim()).toBe('');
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

  it('carries the audit view-transition name, so a claim glides it to Started', () => {
    // Act
    const { fixture } = setup();

    // Assert
    const row = (fixture.nativeElement as HTMLElement).querySelector<HTMLElement>('fd-board-row')!;
    expect(row.style.getPropertyValue('view-transition-name')).toBe('fd-card-audit');
  });

  it('fades in when it changed group without a glide', () => {
    // Act
    const { el } = setup({ audit: { ...QUEUED, moved: true } });

    // Assert
    expect(el.querySelector('.fd-board-moved')).not.toBeNull();
  });
});

describe('AuditRowComponent once claimed', () => {
  const claimed: AuditView = { band: 'started', workerRunId: 'run-audit', claimedAt: REQUESTED_AT, moved: false };

  it('fills its slot pip and reads Running with the time since the claim', () => {
    // Act
    const { el } = setup({ audit: claimed, activity: runningActivity() });

    // Assert
    expect(el.querySelectorAll('.slot-pip--filled')).toHaveLength(1);
    expect(el.querySelector('.board-row__marker')?.textContent?.trim()).toBe('Running · 8m');
  });

  it('reads Preparing source until the run logs an event', () => {
    // Act
    const { el } = setup({ audit: claimed, activity: { ...runningActivity(), lastEventAt: null } });

    // Assert
    expect(el.querySelector('.board-row__marker')?.textContent?.trim()).toBe('Preparing source · 8m');
  });
});
