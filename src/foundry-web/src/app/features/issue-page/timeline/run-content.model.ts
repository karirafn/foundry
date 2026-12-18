import { IssueDetail } from '../../issues/issue.model';
import { formatCost, formatDuration, formatTokens } from '../../issues/run-stats.format';
import { RevertedFile, SecretFinding, WorkerRunDetail } from '../../workers/worker-run.model';
import { sentenceCase } from '../../../shared/components/lifecycle-rail/lifecycle-steps';
import { getFailureCategoryDisplay } from '../../../shared/utils/failure-category';

const SHORT_SHA_LENGTH = 7;

export interface ContentRow {
  readonly label: string;
  readonly value: string;
}

/** What an opened implement or revision run leads with: its failure first, then what it published. */
export interface ImplementContent {
  readonly failure: { readonly category: string; readonly summary: string | null } | null;
  readonly commits: readonly string[];
  readonly head: {
    readonly shortSha: string;
    readonly fullSha: string;
    readonly href: string | null;
    readonly count: string;
  } | null;
  readonly pullRequestSummary: string | null;
  readonly revertedFiles: readonly RevertedFile[];
  readonly secretFindings: readonly SecretFinding[];
}

export function failureOf(run: WorkerRunDetail): ImplementContent['failure'] {
  if (run.state !== 'failed' && run.failureCategory === null) {
    return null;
  }
  const category = run.failureCategory === null
    ? 'Failed'
    : (getFailureCategoryDisplay(run.failureCategory)?.label ?? sentenceCase(run.failureCategory));
  return { category, summary: run.failureSummary };
}

export function implementContent(run: WorkerRunDetail): ImplementContent {
  const publish = run.publish;
  return {
    failure: failureOf(run),
    commits: run.publishedCommitSubjects ?? [],
    head: publish
      ? {
        shortSha: publish.headSha.slice(0, SHORT_SHA_LENGTH),
        fullSha: publish.headSha,
        href: publish.headCommitUrl,
        count: `${publish.branchCommitCount} ${publish.branchCommitCount === 1 ? 'commit' : 'commits'} on the branch`,
      }
      : null,
    pullRequestSummary: run.pullRequestSummary ?? null,
    revertedFiles: run.revertedFiles,
    secretFindings: run.secretFindings,
  };
}

const OUTCOMES: Readonly<Record<string, string>> = {
  ready: 'Ready',
  needs_input: 'Needs input',
  blocked: 'Blocked',
};

/**
 * An opened triage run's rows. The issue's latest verdict, demand and screenshots belong to its newest triage run
 * only; an older one shows the kind it judged. A row without a value is left out.
 */
export function triageRows(run: WorkerRunDetail | null, detail: IssueDetail | null, newest: boolean): readonly ContentRow[] {
  const rows: ContentRow[] = [];
  const triage = newest ? (detail?.triage ?? null) : null;
  if (triage !== null) {
    rows.push({ label: 'Verdict', value: OUTCOMES[triage.outcome] ?? sentenceCase(triage.outcome) });
  }
  const kind = triage?.kind ?? run?.kind ?? null;
  if (kind !== null) {
    rows.push({ label: 'Kind', value: sentenceCase(kind) });
  }
  if (newest && detail?.implementDemand) {
    const demand = sentenceCase(detail.implementDemand);
    rows.push({ label: 'Demand', value: detail.demandReason ? `${demand}: ${detail.demandReason}` : demand });
  }
  if (triage?.screenshots) {
    const screenshots = triage.screenshots === 'required' ? 'Required' : 'None';
    rows.push({
      label: 'Screenshots',
      value: triage.screenshotsReason ? `${screenshots}: ${triage.screenshotsReason}` : screenshots,
    });
  }
  return rows;
}

function counts(record: Readonly<Record<string, number>>): string {
  return Object.entries(record)
    .map(([name, count]) => (count > 1 ? `${name} ×${count}` : name))
    .join(', ');
}

/** Run details: what the run cost and used. A value the run does not know is left out. */
export function runDetailRows(run: WorkerRunDetail): readonly ContentRow[] {
  const rows: ContentRow[] = [];
  const push = (label: string, value: string | null | undefined): void => {
    if (value !== null && value !== undefined && value !== '') {
      rows.push({ label, value });
    }
  };
  push('Model', run.model);
  push('Effort', run.effort === null || run.effort === undefined ? null : sentenceCase(run.effort));
  push('Duration', run.durationMs === null ? null : formatDuration(run.durationMs));
  push('Turns', run.numTurns === null ? null : String(run.numTurns));
  if (run.inputTokens !== null || run.outputTokens !== null) {
    push(
      'Tokens',
      [
        run.inputTokens === null ? null : `${formatTokens(run.inputTokens)} input`,
        run.outputTokens === null ? null : `${formatTokens(run.outputTokens)} output`,
      ].filter((p) => p !== null).join(', '),
    );
  }
  push('Cost', run.totalCostUsd === null ? null : formatCost(run.totalCostUsd));
  const errors = run.toolErrors;
  if (errors) {
    push('Failed tool calls', counts(errors.failedToolCalls));
    push('Missing binaries', counts(errors.missingBinaries));
  }
  return rows;
}
