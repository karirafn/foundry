import { ChangeDetectionStrategy, Component, InputSignal, Signal, computed, input } from '@angular/core';
import { formatElapsed } from '../../../../shared/utils/agent-activity-format';
import { AUDIT_PHASES, AuditPhase, LastAudit, currentPhase, failedPhase } from '../audit-schedule.model';

type NodeStatus = 'done' | 'current' | 'failed' | 'upcoming';

interface RailNode {
  readonly phase: AuditPhase;
  readonly label: string;
  readonly status: NodeStatus;
  readonly duration: string | null;
}

const LABELS: Readonly<Record<AuditPhase, string>> = {
  queued: 'Queued',
  preparing: 'Preparing',
  running: 'Running',
};

const STATUS_WORDS: Readonly<Record<NodeStatus, string>> = {
  done: 'done',
  current: 'in progress',
  failed: 'failed',
  upcoming: 'not reached',
};

/**
 * An audit's three phases, Queued → Preparing → Running, with how long each took. It follows the
 * lifecycle rail's look and keyframes, and stays after a failure as a record with the failed phase marked.
 */
@Component({
  selector: 'fd-audit-phase-rail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './audit-phase-rail.html',
  styleUrl: './audit-phase-rail.scss',
})
export class AuditPhaseRailComponent {
  readonly audit: InputSignal<LastAudit> = input.required<LastAudit>();
  /** Epoch milliseconds, for the current phase's live elapsed time. */
  readonly now: InputSignal<number> = input.required<number>();

  protected readonly statusWords = STATUS_WORDS;

  protected readonly nodes: Signal<readonly RailNode[]> = computed(() => {
    const audit = this.audit();
    const current = currentPhase(audit);
    const failed = failedPhase(audit);
    const marked = current ?? failed;
    const markedIndex = marked === null ? AUDIT_PHASES.length : AUDIT_PHASES.indexOf(marked);
    const starts = [audit.startedAt, audit.claimedAt, audit.runStartedAt];
    return AUDIT_PHASES.map((phase, i): RailNode => {
      const status: NodeStatus =
        i < markedIndex ? 'done' : i > markedIndex ? 'upcoming' : current !== null ? 'current' : 'failed';
      const start = starts[i];
      const end =
        status === 'current' ? new Date(this.now()).toISOString()
        : status === 'failed' ? audit.endedAt
        : (starts[i + 1] ?? null);
      const showDuration = status !== 'upcoming' && start !== null && end !== null;
      return {
        phase,
        label: LABELS[phase],
        status,
        duration: showDuration ? formatElapsed(Date.parse(end) - Date.parse(start)) : null,
      };
    });
  });
}
