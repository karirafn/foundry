import { formatDate } from '@angular/common';
import { formatElapsed } from '../../shared/utils/agent-activity-format';
import { PausedHost } from './settings.model';

export interface ImprovementWaitInput {
  /** Null while the settings load, so the Self-improvement reason does not apply yet. */
  readonly selfImprovementEnabled: boolean | null;
  readonly dispatchPaused: boolean;
  readonly usageLimitResetsAt: string | null;
  readonly pausedHosts: readonly PausedHost[];
  /** Null when the client has no host for the run's source repository. */
  readonly sourceHost: string | null;
  readonly waitingSince: string | null;
  /** Epoch milliseconds. */
  readonly now: number;
}

/** Why a requested improvement run (post-mortem or audit) has no Worker Slot yet; the first reason that holds wins. */
export function improvementWaitReason(input: ImprovementWaitInput): string {
  if (input.selfImprovementEnabled === false) {
    return 'Waiting: Self-improvement is off';
  }
  if (input.dispatchPaused) {
    return 'Waiting: Dispatch is paused';
  }
  if (input.usageLimitResetsAt !== null && Date.parse(input.usageLimitResetsAt) > input.now) {
    return `Waiting: Usage limit · resumes ${formatDate(input.usageLimitResetsAt, 'HH:mm', 'en-US')}`;
  }
  const sourceHost = input.sourceHost?.toLowerCase() ?? null;
  const pausedHost = sourceHost === null ? undefined : input.pausedHosts.find((h) => h.host.toLowerCase() === sourceHost);
  if (pausedHost !== undefined) {
    return `Waiting: ${pausedHost.host} is paused`;
  }
  if (input.waitingSince === null) {
    return 'Waiting for a free slot';
  }
  return `Waiting for a free slot · ${formatElapsed(input.now - Date.parse(input.waitingSince))}`;
}
