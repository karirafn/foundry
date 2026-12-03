import {
  Component,
  ElementRef,
  InputSignal,
  OutputEmitterRef,
  Signal,
  computed,
  inject,
  input,
  output,
  viewChild,
} from '@angular/core';
import { NgClass } from '@angular/common';
import { IssueSummary, RunStats, LIVE_STATES, PublishPhase, QUEUED_TIER_STATES } from '../issue.model';
import { LifecycleStep, currentStep } from '../lifecycle.model';
import { cardAccentFor, resolveStateDisplay } from '../../../shared/utils/state-display';
import { StateBadgeComponent } from '../../../shared/components/state-badge/state-badge';
import { SafeHrefPipe } from '../../../shared/pipes/safe-href.pipe';
import { TickerService } from '../../../core/services/ticker.service';
import { AGENT_SILENCE_THRESHOLD_MINUTES, AgentActivity, agentActivitySummary, isPreparing } from '../../../core/models/agent-activity.model';
import { ProviderTerminology, providerTerminology } from '../../../shared/utils/provider.util';
import { RebaseOutcomeBadge, rebaseOutcomeBadge } from '../rebase-outcome.format';
import { MergeOutcomeBadge, mergeOutcomeBadge } from '../merge-outcome.format';
import { ReviewOutcomeBadge, reviewOutcomeBadge } from '../review-outcome.format';
import {
  describeTokenTotal,
  formatCost as _formatCostImpl,
  formatDuration as _formatDurationImpl,
  formatTokenTotal,
  tokenTotalKind,
  untrackedRunsText,
} from '../run-stats.format';
import type { TokenTotal } from '../../workers/run-totals.model';

const REPO_WARNING_STATES = new Set<string>([
  'queued',
  'detected',
  'revision_queued',
  'continuation_queued',
  'triage_queued',
]);
const EM_DASH = '—';

// Re-export shared helpers so existing imports from this module continue to work.
export { formatCost, formatDuration } from '../run-stats.format';

const WARNING_CLASSES: Record<string, string> = {
  ineligible: 'issue-card__repo-warning--ineligible',
  unreachable: 'issue-card__repo-warning--unreachable',
};

interface ChecksOutcomeDisplay {
  readonly label: string;
  readonly cssClass: string;
}

const CHECKS_OUTCOME_DISPLAY: Record<string, ChecksOutcomeDisplay> = {
  still_failing: { label: 'Checks: failing', cssClass: 'issue-card__checks-badge--error' },
  infrastructure_failed: { label: "Checks: CI couldn't run", cssClass: 'issue-card__checks-badge--warning' },
  unreadable: { label: 'Checks: unreadable', cssClass: 'issue-card__checks-badge--warning' },
  none_detected: { label: 'No CI detected', cssClass: 'issue-card__checks-badge--muted' },
  unfinished: { label: 'Checks: unfinished', cssClass: 'issue-card__checks-badge--warning' },
};

function timeAgo(dateString: string): string {
  const now = Date.now();
  const then = new Date(dateString).getTime();
  const diffMs = now - then;
  const diffSeconds = Math.floor(diffMs / 1000);

  if (diffSeconds < 60) {
    return 'just now';
  }

  const diffMinutes = Math.floor(diffSeconds / 60);
  if (diffMinutes < 60) {
    return `${diffMinutes} minute${diffMinutes === 1 ? '' : 's'} ago`;
  }

  const diffHours = Math.floor(diffMinutes / 60);
  if (diffHours < 24) {
    return `${diffHours} hour${diffHours === 1 ? '' : 's'} ago`;
  }

  const diffDays = Math.floor(diffHours / 24);
  if (diffDays < 30) {
    return `${diffDays} day${diffDays === 1 ? '' : 's'} ago`;
  }

  const diffMonths = Math.floor(diffDays / 30);
  if (diffMonths < 12) {
    return `${diffMonths} month${diffMonths === 1 ? '' : 's'} ago`;
  }

  const diffYears = Math.floor(diffMonths / 12);
  return `${diffYears} year${diffYears === 1 ? '' : 's'} ago`;
}

function silentMinutes(since: string): number | null {
  const now = Date.now();
  const then = new Date(since).getTime();
  const diffMinutes = Math.floor((now - then) / 60000);
  return diffMinutes >= AGENT_SILENCE_THRESHOLD_MINUTES ? diffMinutes : null;
}

function hasVisiblePills(stats: RunStats): boolean {
  return (
    stats.runCount > 1 ||
    stats.durationMs !== null ||
    stats.numTurns !== null ||
    stats.totalCostUsd !== null ||
    hasTokenRuns(stats.inputTokens) ||
    hasTokenRuns(stats.outputTokens)
  );
}

// A token metric is shown once any run with a result summary contributed to it, known or not.
function hasTokenRuns(tokens: TokenTotal): boolean {
  return tokenTotalKind(tokens) !== 'none';
}

// The untracked-run count rides along wherever a partial or unknown total is described.
function isUntracked(tokens: TokenTotal): boolean {
  const kind = tokenTotalKind(tokens);
  return kind === 'partial' || kind === 'unknown';
}

@Component({
  selector: 'fd-issue-card',
  standalone: true,
  imports: [StateBadgeComponent, SafeHrefPipe, NgClass],
  template: `
    <!--
      The root is a non-interactive container: HTML forbids links inside a <button>, so the
      control that opens the issue pane is the dedicated title button below and the links are its
      siblings. The container click handler keeps the whole card as the pointer hit area; keyboard
      and assistive-technology users reach the title button directly.
    -->
    <div
      class="issue-card"
      [ngClass]="_accentClass()"
      (click)="onCardClick()"
    >
      @if (_isQueuedTier()) {
        <div
          class="issue-card__queue-position"
          [ngClass]="{ 'issue-card__queue-position--next': isNextUp() }"
          aria-hidden="true"
        >{{ _queuePositionDisplay() }}</div>
      }
      <div class="issue-card__body">
        <div class="issue-card__meta" aria-hidden="true">
          <span class="issue-card__number">#{{ issue().issueNumber }}</span>
          <span class="issue-card__separator" aria-hidden="true">·</span>
          <span class="issue-card__slug">{{ issue().repositorySlug }}</span>
          <div class="issue-card__badge">
            <fd-state-badge
              [state]="issue().state"
              [failureClassification]="issue().failureClassification"
              [publishPhase]="_publishPhase()"
              [currentStep]="_currentStep()"
              [revisionTriggerKind]="issue().revisionTriggerKind"
            />
            @if (_checksOutcomeDisplay(); as outcome) {
              <span
                class="badge issue-card__checks-badge"
                [class]="outcome.cssClass"
                role="img"
                [attr.aria-label]="outcome.label"
                aria-hidden="true"
              >{{ outcome.label }}</span>
            }
            @if (_rebaseOutcomeDisplay(); as rebase) {
              <span
                class="badge issue-card__checks-badge issue-card__rebase-badge"
                [class]="rebase.cssClass"
                role="img"
                [attr.aria-label]="rebase.label"
                aria-hidden="true"
              >{{ rebase.label }}</span>
            }
            @if (_reviewOutcomeDisplay(); as review) {
              <span
                class="badge issue-card__checks-badge issue-card__review-badge"
                [class]="review.cssClass"
                role="img"
                [attr.aria-label]="review.label"
                aria-hidden="true"
              >{{ review.label }}</span>
            }
            @if (_mergeOutcomeDisplay(); as merge) {
              <span
                class="badge issue-card__checks-badge issue-card__merge-badge"
                [class]="merge.cssClass"
                role="img"
                [attr.aria-label]="merge.label"
                aria-hidden="true"
              >{{ merge.label }}</span>
            }
            @if (repoWarningLabel()) {
              <span
                class="issue-card__repo-warning"
                [ngClass]="_warningClass()"
              >
                <svg
                  class="issue-card__repo-warning-icon"
                  xmlns="http://www.w3.org/2000/svg"
                  width="11"
                  height="11"
                  viewBox="0 0 24 24"
                  fill="none"
                  stroke="currentColor"
                  stroke-width="2.5"
                  stroke-linecap="round"
                  stroke-linejoin="round"
                  aria-hidden="true"
                >
                  <path d="M10.29 3.86L1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z" />
                  <line x1="12" y1="9" x2="12" y2="13" />
                  <line x1="12" y1="17" x2="12.01" y2="17" />
                </svg>
                {{ repoWarningLabel() }}
              </span>
            }
          </div>
        </div>

        <div
          class="issue-card__title"
          [attr.title]="issue().title"
        ><button
          #openButton
          type="button"
          class="issue-card__toggle"
          aria-haspopup="dialog"
          [attr.aria-label]="issueAriaLabel()"
          (keydown)="onKeydown($event)"
        >{{ issue().title }}</button></div>

        @if (_agentActivityLine(); as agentLine) {
          <div class="issue-card__agent-activity" [attr.title]="agentLine" aria-hidden="true">{{ agentLine }}</div>
        }

        @if (_visibleRunStats(); as stats) {
          <div class="issue-card__run-stats" aria-hidden="true">
            @if (stats.runCount > 1) {
              <span class="issue-card__stat-pill issue-card__stat-pill--run-count issue-card__stat-pill--warning">
                <svg class="issue-card__stat-icon" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                  <polyline points="23 4 23 10 17 10" />
                  <polyline points="1 20 1 14 7 14" />
                  <path d="M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15" />
                </svg>
                <span class="sr-only">Run count: </span><span class="issue-card__stat-value">{{ stats.runCount }}<span class="sr-only"> runs</span></span>
              </span>
            }
            @if (stats.durationMs !== null) {
              <span class="issue-card__stat-pill issue-card__stat-pill--duration">
                <svg class="issue-card__stat-icon" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                  <circle cx="12" cy="12" r="9" />
                  <polyline points="12 7 12 12 15 14" />
                </svg>
                <span class="sr-only">Duration: </span><span class="issue-card__stat-value">{{ _formatDuration(stats.durationMs) }}</span>
              </span>
            }
            @if (stats.numTurns !== null) {
              <span class="issue-card__stat-pill issue-card__stat-pill--turns">
                <svg class="issue-card__stat-icon" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                  <path d="M21 11.5a8.38 8.38 0 0 1-.9 3.8 8.5 8.5 0 0 1-7.6 4.7 8.38 8.38 0 0 1-3.8-.9L3 21l1.9-5.7a8.38 8.38 0 0 1-.9-3.8 8.5 8.5 0 0 1 4.7-7.6 8.38 8.38 0 0 1 3.8-.9h.5a8.48 8.48 0 0 1 8 8v.5z" />
                </svg>
                <span class="sr-only">Turns: </span><span class="issue-card__stat-value">{{ stats.numTurns }}<span class="sr-only"> turns</span></span>
              </span>
            }
            @if (stats.totalCostUsd !== null) {
              <span class="issue-card__stat-pill issue-card__stat-pill--cost">
                <svg class="issue-card__stat-icon" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                  <circle cx="12" cy="12" r="9" />
                  <path d="M14.8 9.3a2.6 2.6 0 0 0-2.8-1.3c-1.3.2-2.2 1-2.2 2 0 1.2 1.1 1.6 2.6 2 1.7.4 2.8.9 2.8 2.1 0 1.1-1 1.9-2.4 2a2.7 2.7 0 0 1-2.8-1.4" />
                  <line x1="12" y1="6" x2="12" y2="8" />
                  <line x1="12" y1="16" x2="12" y2="18" />
                </svg>
                <span class="sr-only">Cost: </span><span class="issue-card__stat-value">{{ _formatCost(stats.totalCostUsd) }}<span class="sr-only"> USD</span></span>
              </span>
            }
            @if (_hasTokenRuns(stats.inputTokens) || _hasTokenRuns(stats.outputTokens)) {
              <span class="issue-card__stat-pill issue-card__stat-pill--input-tokens" [attr.title]="_tokenPillTitle(stats.inputTokens, 'input tokens')">
                <svg class="issue-card__stat-icon" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                  <line x1="12" y1="19" x2="12" y2="5" />
                  <polyline points="6 11 12 5 18 11" />
                </svg>
                <span class="sr-only">Input tokens: </span><span class="issue-card__stat-value">{{ _formatTokenTotal(stats.inputTokens) }}<span class="sr-only">{{ _tokenPillSrSuffix(stats.inputTokens, 'input tokens') }}</span></span>
              </span>
            }
            @if (_hasTokenRuns(stats.outputTokens)) {
              <span class="issue-card__stat-pill issue-card__stat-pill--output-tokens" [attr.title]="_tokenPillTitle(stats.outputTokens, 'output tokens')">
                <svg class="issue-card__stat-icon" width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                  <line x1="12" y1="5" x2="12" y2="19" />
                  <polyline points="6 13 12 19 18 13" />
                </svg>
                <span class="sr-only">Output tokens: </span><span class="issue-card__stat-value">{{ _formatTokenTotal(stats.outputTokens) }}<span class="sr-only">{{ _tokenPillSrSuffix(stats.outputTokens, 'output tokens') }}</span></span>
              </span>
            }
          </div>
        }

        <div class="issue-card__footer">
          <span class="issue-card__timestamp" aria-hidden="true">{{ timestamp() }}</span>
          @if (_activityLineVisible()) {
            <span class="issue-card__activity" aria-hidden="true">{{ _activityLineText() }}</span>
          }
          @if (_isChecksPending()) {
            <span class="issue-card__checks-status" aria-hidden="true">Waiting on checks</span>
          }
          @if (_publishStatusText(); as publishStatus) {
            <span class="issue-card__checks-status" aria-hidden="true">{{ publishStatus }}</span>
          }
          <span class="issue-card__footer-links">
            @if (issue().pullRequestUrl | safeHref; as safePrUrl) {
              <a
                class="issue-card__pr-link"
                [href]="safePrUrl"
                target="_blank"
                rel="noopener noreferrer"
                [attr.aria-label]="'View ' + _prTerminology().pullRequest.toLowerCase() + ' for issue #' + issue().issueNumber"
                (click)="onLinkClick($event)"
              >View {{ _prTerminology().prAbbrev }}</a>
            }
            @if (issue().url | safeHref; as safeUrl) {
              <a
                class="issue-card__link"
                [href]="safeUrl"
                target="_blank"
                rel="noopener noreferrer"
                [attr.aria-label]="'View issue #' + issue().issueNumber + ' on ' + issue().repositorySlug"
                (click)="onLinkClick($event)"
              >
                <svg
                  xmlns="http://www.w3.org/2000/svg"
                  width="14"
                  height="14"
                  viewBox="0 0 24 24"
                  fill="none"
                  stroke="currentColor"
                  stroke-width="2"
                  stroke-linecap="round"
                  stroke-linejoin="round"
                  aria-hidden="true"
                >
                  <path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6" />
                  <polyline points="15 3 21 3 21 9" />
                  <line x1="10" y1="14" x2="21" y2="3" />
                </svg>
              </a>
            }
          </span>
        </div>
      </div>
    </div>
  `,
  styleUrl: './issue-card.scss',
})
export class IssueCardComponent {
  readonly issue: InputSignal<IssueSummary> = input.required<IssueSummary>();
  readonly lastActivityAt: InputSignal<string | null> = input<string | null>(null);
  readonly agentActivity: InputSignal<AgentActivity | null> = input<AgentActivity | null>(null);
  readonly isNextUp: InputSignal<boolean> = input<boolean>(false);
  readonly queuePosition: InputSignal<number | null> = input<number | null>(null);
  /** Asks the page to open this issue in the pane; carries the button that focus returns to. */
  readonly open: OutputEmitterRef<HTMLElement> = output<HTMLElement>();

  private readonly _openButton: Signal<ElementRef<HTMLButtonElement>> =
    viewChild.required<ElementRef<HTMLButtonElement>>('openButton');

  private readonly _ticker = inject(TickerService);

  protected readonly _isQueuedTier = computed(() => QUEUED_TIER_STATES.has(this.issue().state));

  protected readonly _isChecksPending = computed(() => this.issue().state === 'checks_pending');

  protected readonly _prTerminology = computed((): ProviderTerminology => providerTerminology(this.issue().providerType ?? ''));

  protected readonly _checksOutcomeDisplay = computed((): ChecksOutcomeDisplay | null => {
    const outcome = this.issue().checksOutcome;
    if (outcome == null || outcome === 'passed') {
      return null;
    }
    return CHECKS_OUTCOME_DISPLAY[outcome] ?? null;
  });

  protected readonly _rebaseOutcomeDisplay = computed((): RebaseOutcomeBadge | null =>
    rebaseOutcomeBadge(this.issue().rebaseOutcome, this.issue().rebaseSkippedReason));

  protected readonly _reviewOutcomeDisplay = computed((): ReviewOutcomeBadge | null =>
    reviewOutcomeBadge(this.issue().reviewOutcome, this.issue().reviewSkippedReason));

  protected readonly _mergeOutcomeDisplay = computed((): MergeOutcomeBadge | null =>
    mergeOutcomeBadge(this.issue().mergeOutcome, this.issue().mergeSkippedReason));

  protected readonly _queuePositionDisplay = computed((): string => {
    const pos = this.queuePosition();
    return typeof pos === 'number' ? String(pos) : EM_DASH;
  });

  readonly _accentClass = computed(() => {
    const accent = cardAccentFor(this.issue().state);
    const hasGutter = this._isQueuedTier() ? 'issue-card--has-gutter' : '';
    const accentClass = accent === 'working' ? 'issue-card--working' : accent === 'ready' ? 'issue-card--ready' : '';
    return [accentClass, hasGutter].filter(Boolean).join(' ');
  });

  protected readonly _currentStep = computed((): LifecycleStep | null => currentStep(this.issue().lifecycle));

  /**
   * The run's publish phase, set only on a working issue. While it is set the agent has exited, so
   * the agent and activity lines are hidden: lastActivityAt stays in the hub map and the silence
   * timer would otherwise keep growing.
   */
  protected readonly _publishPhase = computed((): PublishPhase | null => {
    const issue = this.issue();
    return LIVE_STATES.has(issue.state) ? (issue.publishPhase ?? null) : null;
  });

  /** Footer status while publishing, e.g. "Publishing commits"; null otherwise. */
  protected readonly _publishStatusText = computed((): string | null => {
    switch (this._publishPhase()) {
      case 'publishing':
        return 'Publishing commits';
      case 'retrying':
        return 'Publish failed, retrying';
      case 'held':
        return 'Waiting to publish';
      default:
        return null;
    }
  });

  /** Live-run lines (agent and activity) show only while the agent runs. */
  private readonly _showsLiveRunLines = computed(
    () => LIVE_STATES.has(this.issue().state) && this._publishPhase() === null);

  /** One-line Agent Activity summary, e.g. "developer · Running tests (3/7)". */
  readonly _agentActivityLine = computed((): string | null => {
    const activity = this.agentActivity();
    if (activity === null || isPreparing(activity) || !this._showsLiveRunLines()) {
      return null;
    }
    return agentActivitySummary(activity);
  });

  /**
   * Silence is measured from the agent's last stream-json event (LastEventAt). Until the first
   * Agent Activity payload arrives it falls back to the container-alive LastActivityAt.
   */
  private readonly _silenceSince = computed((): string | null =>
    this.agentActivity()?.lastEventAt ?? this.lastActivityAt());

  /** Silence badge text, e.g. "silent 6m · Bash running", or null below the threshold. */
  private readonly _silenceText = computed((): { short: string; long: string } | null => {
    void this._ticker.tick();
    const since = this._silenceSince();
    const minutes = since !== null ? silentMinutes(since) : null;
    if (minutes === null) {
      return null;
    }
    const tool = this.agentActivity()?.inFlightTool?.name ?? null;
    const toolPart = tool !== null ? ` · ${tool} running` : '';
    return {
      short: `silent ${minutes}m${toolPart}`,
      long: `silent ${minutes} minute${minutes === 1 ? '' : 's'}${tool !== null ? `, ${tool} running` : ''}`,
    };
  });

  readonly _activityLine = computed(() => {
    // Depend on ticker to re-evaluate every ~30s
    void this._ticker.tick();
    if (this._silenceSince() === null || !this._showsLiveRunLines()) {
      return null;
    }
    // No commit count while running: it appears only after publishing, in the run's Published facts.
    const silence = this._silenceText();
    return silence !== null ? silence.short : '';
  });

  /** Whether the activity line should render at all (live state + lastActivityAt present). */
  readonly _activityLineVisible = computed(() => this._activityLine() !== null);

  /** Visual text for the activity line (e.g. "active · silent 7m · Bash running"). */
  readonly _activityLineText = computed(() => {
    const detail = this._activityLine();
    return detail ? `active · ${detail}` : 'active';
  });

  readonly _warningClass = computed(() => {
    const status = this.issue().repositoryEligibilityStatus;
    return status ? (WARNING_CLASSES[status] ?? '') : '';
  });

  readonly _visibleRunStats = computed((): RunStats | null => {
    const stats = this.issue().runStats ?? null;
    if (stats === null || !hasVisiblePills(stats)) {
      return null;
    }
    return stats;
  });

  readonly issueAriaLabel = computed(() => {
    // Depend on ticker so the silence phrase re-evaluates on the same cadence as _activityLine.
    void this._ticker.tick();
    const issue = this.issue();
    const stateLabel = resolveStateDisplay(issue.state, {
      failureClassification: issue.failureClassification,
      revisionTriggerKind: issue.revisionTriggerKind,
      currentStep: this._currentStep(),
    }).ariaLabel;
    const nextUp = this.isNextUp() ? 'Next up. ' : '';
    const queuePositionPart = this._buildQueuePositionAriaClause();
    const base = `${nextUp}${queuePositionPart}Issue #${issue.issueNumber}: ${issue.title}. State: ${stateLabel}`;
    const warning = this.repoWarningLabel();
    const warningPart = warning ? ` ${warning}` : '';
    const outcome = this._checksOutcomeDisplay();
    const checksPart = outcome ? ` ${outcome.label}.` : '';
    const rebase = this._rebaseOutcomeDisplay();
    const rebasePart = rebase ? ` ${rebase.label}.` : '';
    const review = this._reviewOutcomeDisplay();
    const reviewPart = review ? ` ${review.label}.` : '';
    const merge = this._mergeOutcomeDisplay();
    const mergePart = merge ? ` ${merge.label}.` : '';
    const waitingPart = this._isChecksPending() ? ' Waiting on checks.' : '';
    const runStatsPart = this._buildRunStatsAriaText();
    const publishPart = this._buildPublishAriaText();
    const activityPart = this._buildActivityAriaText();
    return `${base}${warningPart}${checksPart}${rebasePart}${reviewPart}${mergePart}${waitingPart}${runStatsPart}${publishPart}${activityPart}`;
  });

  private _buildQueuePositionAriaClause(): string {
    // Skip clause for rank-1 (isNextUp covers it) and for non-queued-tier cards.
    // Also skip when queuePosition is null (not-dispatchable).
    if (this.isNextUp() || !this._isQueuedTier()) {
      return '';
    }
    const pos = this.queuePosition();
    if (typeof pos !== 'number') {
      return '';
    }
    return `Queue position ${pos}. `;
  }

  private _buildActivityAriaText(): string {
    if (this._activityLine() === null) {
      return '';
    }
    const agentLine = this._agentActivityLine();
    const agentPart = agentLine !== null ? ` Agent: ${agentLine}.` : '';
    const silence = this._silenceText();
    const silencePart = silence !== null ? `, ${silence.long}` : '';
    return ` Active${silencePart}.${agentPart}`;
  }

  private _buildPublishAriaText(): string {
    switch (this._publishPhase()) {
      case 'publishing':
        return ' Publishing commits.';
      case 'retrying':
        return ' Publish failed, retrying automatically.';
      case 'held':
        return ' Waiting to publish.';
      default:
        return '';
    }
  }

  private _buildRunStatsAriaText(): string {
    const stats = this._visibleRunStats();
    if (stats === null) {
      return '';
    }

    const parts: string[] = [];

    if (stats.runCount > 1) {
      parts.push(`${stats.runCount} runs`);
    }
    if (stats.durationMs !== null) {
      parts.push(_formatDurationImpl(stats.durationMs));
    }
    if (stats.numTurns !== null) {
      parts.push(`${stats.numTurns} turns`);
    }
    if (stats.totalCostUsd !== null) {
      parts.push(_formatCostImpl(stats.totalCostUsd));
    }
    if (hasTokenRuns(stats.inputTokens)) {
      parts.push(describeTokenTotal(stats.inputTokens, 'input tokens'));
    }
    if (hasTokenRuns(stats.outputTokens)) {
      parts.push(describeTokenTotal(stats.outputTokens, 'output tokens'));
    }

    return ` Run stats: ${parts.join(', ')}.`;
  }

  repoWarningLabel(): string | null {
    const issue = this.issue();
    if (!REPO_WARNING_STATES.has(issue.state)) {
      return null;
    }
    const status = issue.repositoryEligibilityStatus;
    if (status === 'ineligible') {
      return 'Repo ineligible';
    }
    if (status === 'unreachable') {
      return 'Repo unreachable';
    }
    return null;
  }

  timestamp(): string {
    return timeAgo(this.issue().detectedAt);
  }

  protected _formatCost(value: number): string {
    return _formatCostImpl(value);
  }

  protected _formatDuration(ms: number): string {
    return _formatDurationImpl(ms);
  }

  protected _hasTokenRuns(tokens: TokenTotal): boolean {
    return hasTokenRuns(tokens);
  }

  protected _formatTokenTotal(tokens: TokenTotal): string {
    return formatTokenTotal(tokens);
  }

  // Screen-reader tail after the visible value: the metric noun, plus the untracked-run count
  // when the total is partial or unknown.
  protected _tokenPillSrSuffix(tokens: TokenTotal, noun: string): string {
    const untracked = untrackedRunsText(tokens);
    return untracked === null ? ` ${noun}` : ` ${noun}, ${untracked}`;
  }

  // Hover title for a partial or unknown total, e.g. "At least 1,234 input tokens, 2 runs
  // untracked"; null (no title) when the total is exact.
  protected _tokenPillTitle(tokens: TokenTotal, noun: string): string | null {
    if (!isUntracked(tokens)) {
      return null;
    }
    const description = describeTokenTotal(tokens, noun);
    return description.charAt(0).toUpperCase() + description.slice(1);
  }

  onCardClick(): void {
    this.open.emit(this._openButton().nativeElement);
  }

  onLinkClick(event: MouseEvent): void {
    event.stopPropagation();
  }

  onKeydown(event: KeyboardEvent): void {
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault();
      this.open.emit(this._openButton().nativeElement);
    }
  }
}
