import { LifecycleStep } from '../../../features/issues/lifecycle.model';
import { sentenceCase } from '../lifecycle-rail/lifecycle-steps';
import { StepChipTone } from './step-chip';

export interface StepChipView {
  readonly label: string;
  readonly tone: StepChipTone;
}

const RUNNING_LABELS: Readonly<Record<string, string>> = {
  publish: 'Publishing…',
  rebase: 'Rebasing…',
  checks: 'Checks running…',
  merge: 'Merging…',
};

// A merge waits in the catch-up queue (ADR 0111); a publish waits on a Publish Hold.
const WAITING_LABELS: Readonly<Record<string, string>> = {
  publish: 'Waiting to publish',
  merge: 'Waiting to catch up',
};

/**
 * The chip for the issue's current lifecycle step: a run starting, or a step Foundry's own code
 * runs or waits on. Claude and person steps, queue waits and failures show no chip; the state
 * badge and callout carry those.
 */
export function stepChipFor(current: LifecycleStep | null, prAbbrev: string): StepChipView | null {
  if (current === null) {
    return null;
  }
  if (current.phase === 'preparing') {
    return { label: 'Preparing…', tone: 'working' };
  }
  if (current.actor !== 'code') {
    return null;
  }
  switch (current.phase) {
    case 'running':
      return { label: runningLabel(current.step, prAbbrev), tone: 'working' };
    case 'retrying':
      return { label: `Retrying ${current.step.replaceAll('_', ' ')}…`, tone: 'warning' };
    case 'waiting':
      return Object.hasOwn(WAITING_LABELS, current.step) ? { label: WAITING_LABELS[current.step], tone: 'waiting' } : null;
    default:
      return null;
  }
}

function runningLabel(step: string, prAbbrev: string): string {
  if (step === 'mark_ready') {
    return `Marking ${prAbbrev} ready…`;
  }
  return Object.hasOwn(RUNNING_LABELS, step) ? RUNNING_LABELS[step] : `${sentenceCase(step)}…`;
}
