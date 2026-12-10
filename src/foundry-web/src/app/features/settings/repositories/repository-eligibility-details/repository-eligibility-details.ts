import { ChangeDetectionStrategy, Component, InputSignal, OutputEmitterRef, input, output } from '@angular/core';
import { EligibilityReason, EligibilityStatus, EligibilityViolation, EligibilityWarning } from '../repository.model';
import { RouterLink } from '@angular/router';
import { providerDisplayName } from '../../../../shared/utils/provider.util';
import { unreachableGracePackageSourceUrl, unreadablePackageSourceUrl } from '../../package-sources/package-source.model';
import { isCannotPushViolation } from '../repository-add-outcome/repository-add-outcome';
import { unreachableExplanation } from '../repository-eligibility-unreachable.util';

@Component({
  selector: 'fd-repository-eligibility-details',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <div class="repository-eligibility-details" [id]="panelId()">
      <div class="repository-eligibility-details__header">
        <h3 class="repository-eligibility-details__heading">
          {{ _heading() }}
        </h3>
        <button
          class="repository-eligibility-details__recheck-btn"
          type="button"
          [disabled]="recheckPending() || reason() === 'rate-limited'"
          [attr.title]="reason() === 'rate-limited' ? _rateLimitTitle() : null"
          (click)="recheck.emit()"
        >{{ recheckPending() ? 'Re-checking...' : 'Re-check' }}</button>
      </div>

      @if (status() === 'ineligible') {
        <ul class="repository-eligibility-details__violations" aria-label="Eligibility violations">
          @for (violation of violations(); track violation.rule) {
            <li class="repository-eligibility-details__violation">
              {{ violation.description }}
              @if (_packageSourceUrl(violation.rule); as sourceUrl) {
                <a
                  class="repository-eligibility-details__package-source-link"
                  routerLink="/settings/package-sources"
                  [queryParams]="{ source: sourceUrl }"
                  [attr.aria-label]="'View package source ' + sourceUrl + ' in Package sources settings'"
                >View package source</a>
              }
              @if (_isCannotPush(violation)) {
                <a
                  class="repository-eligibility-details__account-link"
                  routerLink="/settings/accounts"
                  [attr.aria-label]="'View account ' + accountName() + ' in Accounts settings'"
                >View account</a>
              }
            </li>
          }
        </ul>
      }

      @if (status() === 'unreachable') {
        <p class="repository-eligibility-details__explanation">
          {{ _unreachableExplanation() }}
        </p>
      }

      @if (warnings().length > 0) {
        <ul class="repository-eligibility-details__warnings" aria-label="Eligibility warnings">
          @for (warning of warnings(); track warning.rule) {
            <li class="repository-eligibility-details__warning">
              {{ warning.description }}
              @if (_gracePackageSourceUrl(warning.rule); as sourceUrl) {
                <a
                  class="repository-eligibility-details__package-source-link"
                  routerLink="/settings/package-sources"
                  [queryParams]="{ source: sourceUrl }"
                  [attr.aria-label]="'View package source ' + sourceUrl + ' in Package sources settings'"
                >View package source</a>
              }
            </li>
          }
        </ul>
      }

      <span
        class="repository-eligibility-details__recheck-error"
        [attr.aria-hidden]="recheckError() === null"
      >{{ recheckError() ?? '' }}</span>
    </div>
  `,
  styleUrl: './repository-eligibility-details.scss',
})
export class RepositoryEligibilityDetailsComponent {
  readonly status: InputSignal<EligibilityStatus> = input.required<EligibilityStatus>();
  readonly violations: InputSignal<EligibilityViolation[]> = input<EligibilityViolation[]>([]);
  readonly warnings: InputSignal<EligibilityWarning[]> = input<EligibilityWarning[]>([]);
  readonly reason: InputSignal<EligibilityReason | null> = input<EligibilityReason | null>(null);
  readonly recheckPending: InputSignal<boolean> = input<boolean>(false);
  readonly recheckError: InputSignal<string | null> = input<string | null>(null);
  readonly panelId: InputSignal<string> = input.required<string>();
  readonly providerType: InputSignal<string> = input<string>('github');
  readonly accountName: InputSignal<string> = input<string>('');

  readonly recheck: OutputEmitterRef<void> = output<void>();

  protected readonly _packageSourceUrl = unreadablePackageSourceUrl;
  protected readonly _gracePackageSourceUrl = unreachableGracePackageSourceUrl;
  protected readonly _isCannotPush = isCannotPushViolation;

  _heading(): string {
    if (this.status() === 'eligible') {
      return 'Dispatch may soon be blocked';
    }
    if (this.status() !== 'unreachable') {
      return "Why this repository can't be dispatched to";
    }
    const reason = this.reason();
    if (reason === null) {
      return 'Branch protection could not be verified';
    }
    switch (reason) {
      case 'rate-limited':
        return `${providerDisplayName(this.providerType())} API rate limit reached`;
      case 'never-probed':
        return 'Eligibility not yet checked';
      case 'branch-rules-unavailable':
        return 'Branch protection could not be verified';
      case 'access-refused':
        return `${providerDisplayName(this.providerType())} refused the account token`;
    }
    const exhaustive: never = reason;
    return exhaustive;
  }

  _rateLimitTitle(): string {
    return `${providerDisplayName(this.providerType())} rate limit active — Foundry retries automatically`;
  }

  _unreachableExplanation(): string {
    return unreachableExplanation(this.reason(), this.providerType());
  }
}
