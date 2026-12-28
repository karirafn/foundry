import { ChangeDetectionStrategy, Component, InputSignal, Signal, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  BranchRulesOutcome,
  CreateRepositoryResponse,
  EligibilityViolation,
  RepositoryEligibility,
  WebhookProvider,
  WebhookRegistrationOutcome,
  eligibilityStatusLabel,
  isWebhookRegistered,
  webhookProviderWording,
} from '../repository.model';

export type AddOutcomeTone = 'pass' | 'fail' | 'neutral';

export interface AddOutcomeRow {
  key: 'access' | 'branch-rules' | 'eligibility' | 'webhook';
  label: string;
  tone: AddOutcomeTone;
  status: string;
}

/** The default-branch rules eligibility requires — what Foundry applies when allowed. */
export const REQUIRED_BRANCH_RULES: readonly string[] = [
  'Reject direct pushes (require a pull request)',
  'Block force pushes',
  'Block deletion of the default branch',
];

const CANNOT_PUSH_RULE_PREFIX = 'cannot-push:';
const ACCESS_RULE_PREFIXES: readonly string[] = [CANNOT_PUSH_RULE_PREFIX, 'no-credential:'];
const CREDENTIAL_UNREADABLE_RULE = 'credential-unreadable';
const CREDENTIAL_INVALID_RULE = 'credential-invalid';

export function isAccessViolation(violation: EligibilityViolation): boolean {
  return violation.rule === CREDENTIAL_UNREADABLE_RULE
    || violation.rule === CREDENTIAL_INVALID_RULE
    || ACCESS_RULE_PREFIXES.some(prefix => violation.rule.startsWith(prefix));
}

/** Whether the account token lacks a permission Foundry needs on the repository. */
export function isCannotPushViolation(violation: EligibilityViolation): boolean {
  return violation.rule.startsWith(CANNOT_PUSH_RULE_PREFIX);
}

export function accessViolations(eligibility: RepositoryEligibility | null): EligibilityViolation[] {
  return eligibility?.violations.filter(isAccessViolation) ?? [];
}

function accessRow(eligibility: RepositoryEligibility | null): AddOutcomeRow {
  const base = { key: 'access' as const, label: 'Access' };
  if (eligibility === null) {
    return { ...base, tone: 'neutral', status: 'Not checked' };
  }
  const violations = accessViolations(eligibility);
  if (violations.some(isCannotPushViolation)) {
    return { ...base, tone: 'fail', status: 'Missing permissions' };
  }
  if (violations.length > 0) {
    return { ...base, tone: 'fail', status: 'No push access' };
  }
  if (eligibility.status === 'unreachable') {
    return { ...base, tone: 'neutral', status: 'Unverified' };
  }
  return { ...base, tone: 'pass', status: 'Confirmed' };
}

function branchRulesRow(outcome: BranchRulesOutcome): AddOutcomeRow {
  const base = { key: 'branch-rules' as const, label: 'Branch rules' };
  switch (outcome.kind) {
    case 'applied':
      return { ...base, tone: 'pass', status: 'Applied' };
    case 'already-present':
      return { ...base, tone: 'pass', status: 'Already in place' };
    case 'not-requested':
      return { ...base, tone: 'neutral', status: 'Not requested' };
    case 'skipped':
      return { ...base, tone: 'neutral', status: 'Skipped' };
    case 'failed':
      return { ...base, tone: 'fail', status: 'Failed' };
    default:
      return { ...base, tone: 'neutral', status: String(outcome.kind) };
  }
}

function eligibilityRow(eligibility: RepositoryEligibility | null): AddOutcomeRow {
  const base = { key: 'eligibility' as const, label: 'Eligibility' };
  if (eligibility === null) {
    return { ...base, tone: 'neutral', status: 'Not checked' };
  }
  const tone: AddOutcomeTone = eligibility.status === 'eligible'
    ? 'pass'
    : eligibility.status === 'ineligible' ? 'fail' : 'neutral';
  return { ...base, tone, status: eligibilityStatusLabel(eligibility.status) };
}

function webhookRow(outcome: WebhookRegistrationOutcome): AddOutcomeRow {
  const base = { key: 'webhook' as const, label: 'Webhook' };
  if (isWebhookRegistered(outcome)) {
    return { ...base, tone: 'pass', status: 'Registered' };
  }
  // Skipped is neutral: no provider call was made.
  return { ...base, tone: outcome.kind === 'failed' ? 'fail' : 'neutral', status: 'Not registered' };
}

/** Plain-language explanation for a webhook registration that left no hook registered. */
function webhookExplanation(outcome: WebhookRegistrationOutcome, provider: WebhookProvider): string | null {
  const { name, permission } = webhookProviderWording(provider);
  switch (outcome.kind) {
    case 'created':
    case 'updated':
      return null;
    case 'skipped':
      switch (outcome.reason) {
        case 'not-configured':
          return 'Skipped: Foundry has no webhook URL yet. Set it in Dispatch settings; until then this repository polls at its normal interval.';
        case 'token-unreadable':
          return "Skipped: the account token can't be read. Re-enter it on the account, or add the webhook by hand.";
        default:
          return 'Skipped: Foundry did not register the webhook.';
      }
    case 'failed':
      if (outcome.reason === 'insufficient-permission') {
        return `Failed: the account token isn't allowed to manage webhooks on this repository. It needs ${permission}.`;
      }
      return `Failed: ${name} rejected the registration.`;
    default:
      return null;
  }
}

/** Plain-language explanation for a branch-rules outcome that was not `applied`. */
export function branchRulesExplanation(outcome: BranchRulesOutcome): string | null {
  switch (outcome.kind) {
    case 'applied':
      return null;
    case 'already-present':
      return 'The rules eligibility requires were already in place. Foundry made no changes.';
    case 'not-requested':
      return 'Apply branch rules was turned off, so Foundry made no changes.';
    case 'skipped':
      switch (outcome.reason) {
        case 'access-failure':
          return "Skipped: the account token can't confirm the access Foundry needs on this repository, so Foundry left the rules alone.";
        case 'unverifiable':
          return "Skipped: the repository's current rules couldn't be verified, so Foundry left them alone.";
        case 'plan-limit':
          return "Skipped: GitHub doesn't offer branch rules on this repository's plan, so Foundry wrote none.";
        default:
          return 'Skipped: Foundry did not change the rules.';
      }
    case 'failed':
      switch (outcome.reason) {
        case 'insufficient-permission':
          return "Failed: the account token isn't allowed to change rules on this repository. It needs Administration (read and write) on GitHub or the Maintainer role on GitLab.";
        case 'provider-error':
          return 'Failed: the provider rejected the change.';
        default:
          return 'Failed: the rules could not be applied.';
      }
    default:
      return null;
  }
}

/**
 * Outcome checklist for a repository add. Renders only data already received in the create
 * response — rows are revealed with a staggered CSS animation, never timed against server steps.
 */
@Component({
  selector: 'fd-repository-add-outcome',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="repository-add-outcome">
      <ol class="repository-add-outcome__rows" [attr.aria-label]="label()">
        @for (row of _rows(); track row.key) {
          <li
            class="repository-add-outcome__row repository-add-outcome__row--{{ row.tone }}"
            [attr.data-row]="row.key"
          >
            <span class="repository-add-outcome__icon" aria-hidden="true">{{ _icon(row.tone) }}</span>
            <span class="repository-add-outcome__label">{{ row.label }}</span>
            <span class="repository-add-outcome__status">{{ row.status }}</span>

            @if (row.key === 'access' && _accessViolations().length > 0) {
              <ul class="repository-add-outcome__violations">
                @for (violation of _accessViolations(); track violation.rule) {
                  <li>{{ violation.description }}</li>
                }
              </ul>
            }

            @if (row.key === 'branch-rules' && _explanation(); as explanation) {
              <div class="repository-add-outcome__details">
                <p class="repository-add-outcome__reason">{{ explanation }}</p>
                @if (_detail(); as detail) {
                  <p class="repository-add-outcome__detail">{{ detail }}</p>
                }
                <p class="repository-add-outcome__rules-heading">Eligibility requires these default-branch rules:</p>
                <ul class="repository-add-outcome__rules">
                  @for (rule of requiredRules; track rule) {
                    <li>{{ rule }}</li>
                  }
                </ul>
                @if (_settingsUrl(); as url) {
                  <a
                    class="repository-add-outcome__settings-link"
                    [href]="url"
                    target="_blank"
                    rel="noopener"
                  >Open branch rules settings<span class="sr-only"> (opens in a new tab)</span></a>
                }
              </div>
            }

            @if (row.key === 'webhook' && _webhookExplanation(); as explanation) {
              <div class="repository-add-outcome__details">
                <p class="repository-add-outcome__reason">{{ explanation }}</p>
                @if (_webhookDetail(); as detail) {
                  <p class="repository-add-outcome__detail">{{ detail }}</p>
                }
                @if (repositoryLink()) {
                  <a
                    class="repository-add-outcome__repository-link"
                    [routerLink]="['/settings/repositories', response().repository.id]"
                  >View webhook details</a>
                }
              </div>
            }
          </li>
        }
      </ol>
    </div>
  `,
  imports: [RouterLink],
  styleUrl: './repository-add-outcome.scss',
})
export class RepositoryAddOutcomeComponent {
  readonly response: InputSignal<CreateRepositoryResponse> = input.required<CreateRepositoryResponse>();
  /** Accessible name of the checklist. */
  readonly label: InputSignal<string> = input<string>('Add result');
  /** Whether a skipped or failed webhook row links to the repository page. */
  readonly repositoryLink: InputSignal<boolean> = input<boolean>(true);

  protected readonly requiredRules = REQUIRED_BRANCH_RULES;

  protected readonly _rows: Signal<AddOutcomeRow[]> = computed(() => {
    const { repository, branchRules, webhook } = this.response();
    const rows = [
      accessRow(repository.eligibility),
      branchRulesRow(branchRules),
      eligibilityRow(repository.eligibility),
    ];
    return webhook ? [...rows, webhookRow(webhook)] : rows;
  });

  protected readonly _accessViolations: Signal<EligibilityViolation[]> = computed(() =>
    accessViolations(this.response().repository.eligibility)
  );

  protected readonly _explanation: Signal<string | null> = computed(() =>
    branchRulesExplanation(this.response().branchRules)
  );

  protected readonly _detail: Signal<string | null> = computed(() => {
    const outcome = this.response().branchRules;
    return outcome.kind === 'failed' ? outcome.detail ?? null : null;
  });

  protected readonly _settingsUrl: Signal<string | null> = computed(() => {
    const outcome = this.response().branchRules;
    return outcome.kind === 'applied' ? null : outcome.settingsUrl ?? null;
  });

  protected readonly _webhookExplanation: Signal<string | null> = computed(() => {
    const { repository, webhook } = this.response();
    if (!webhook) {
      return null;
    }
    const provider: WebhookProvider = repository.providerType.toLowerCase() === 'gitlab' ? 'gitlab' : 'github';
    return webhookExplanation(webhook, provider);
  });

  protected readonly _webhookDetail: Signal<string | null> = computed(() => {
    const webhook = this.response().webhook;
    return webhook?.kind === 'failed' ? webhook.detail || null : null;
  });

  protected _icon(tone: AddOutcomeTone): string {
    switch (tone) {
      case 'pass':
        return '✓';
      case 'fail':
        return '✕';
      case 'neutral':
        return '–';
    }
  }
}
