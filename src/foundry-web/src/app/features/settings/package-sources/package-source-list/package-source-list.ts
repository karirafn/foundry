import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, InputSignal, OutputEmitterRef, Signal, computed, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { SpinnerComponent } from '../../../../shared/components/spinner/spinner';
import { TooltipDirective } from '../../../../shared/directives/tooltip/tooltip.directive';
import {
  PackageSource,
  PackageSourceAccess,
  PackageSourceProblem,
  PackageSourceRepository,
  PackageSourceStatusTag,
  PackageSourceUnreachable,
  PendingCheck,
  PendingCheckAction,
  assertNever,
  packageSourceAccess,
  packageSourceAnchorId,
  packageSourceProblem,
  packageSourceStatusTag,
} from '../package-source.model';

const MAX_VISIBLE_REPOSITORIES = 4;

interface PackageSourceRowView {
  readonly source: PackageSource;
  readonly pending: PendingCheck | null;
  readonly status: PackageSourceStatusTag | null;
  readonly access: PackageSourceAccess;
  /** Null while a check is pending: the pending text replaces the access line and the problem. */
  readonly problem: PackageSourceProblem | null;
  /** Null while a check is pending, like the problem. */
  readonly unreachable: PackageSourceUnreachable | null;
  readonly visibleRepositories: readonly PackageSourceRepository[];
  readonly overflowRepositories: readonly PackageSourceRepository[];
  readonly overflowLabel: string;
}

@Component({
  selector: 'fd-package-source-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, RouterLink, SpinnerComponent, TooltipDirective],
  template: `
    @if (error()) {
      <div class="package-source-list__error" role="alert">
        <span class="package-source-list__error-message">Failed to load package sources</span>
        <button class="package-source-list__btn package-source-list__retry-btn" type="button" (click)="retry.emit()">Retry</button>
      </div>
    }

    @if (loading()) {
      <div class="package-source-list__loading" role="status">
        <fd-spinner [size]="24" />
        <span class="sr-only">Loading package sources</span>
      </div>
    }

    @if (!loading() && !error() && sources().length === 0) {
      <div class="package-source-list__empty" role="status">
        <p class="package-source-list__empty-heading">No package sources detected</p>
        <p class="package-source-list__empty-description">
          None of your monitored repositories declares a NuGet source other than nuget.org in its root nuget.config.
        </p>
        <a class="package-source-list__empty-link" routerLink="/settings/repositories">Manage repositories</a>
      </div>
    }

    @if (!loading() && !error() && sources().length > 0) {
      @if (_unreadableCount() > 0) {
        <div class="package-source-list__summary">
          <strong>{{ _unreadableSummary() }}</strong>
          Repositories that declare them are Ineligible and dispatch nothing until a check succeeds.
        </div>
      }
      <ul class="package-source-list__list" role="list" aria-label="Package sources">
        @for (row of _rows(); track row.source.id) {
          @let source = row.source;
          @let busy = removingId() === source.id;
          <li
            class="package-source-list__row"
            [class.package-source-list__row--targeted]="targetUrl() === source.url"
            [id]="anchorId(source.url)"
          >
            <div class="package-source-list__main">
              <div class="package-source-list__title-line">
                <span class="package-source-list__url" tabindex="-1">{{ source.url }}</span>
                @if (row.status; as status) {
                  <span class="package-source-list__status package-source-list__status--inline package-source-list__status--{{ status.tone }} package-source-list__status--{{ status.kind }}">
                    @if (status.kind === 'checking') {<fd-spinner [size]="10" />}{{ status.label }}
                  </span>
                }
              </div>
              <p class="package-source-list__meta">
                @if (row.pending; as pending) {
                  {{ _pendingText(pending.action) }}
                } @else {
                  {{ row.access.text }}@if (row.access.checkedAt; as checkedAt) { · checked <time [attr.datetime]="checkedAt">{{ checkedAt | date: 'medium' }}</time>}
                }
              </p>
              @if (row.unreachable; as unreachable) {
                <p class="package-source-list__meta package-source-list__grace">
                  Unreachable since <time [attr.datetime]="unreachable.since">{{ unreachable.since | date: 'medium' }}</time>
                  ({{ unreachable.reason }}); blocks dispatch at
                  <time [attr.datetime]="unreachable.blocksAt">{{ unreachable.blocksAt | date: 'medium' }}</time> if it continues.
                </p>
              }
              <div
                class="package-source-list__meta package-source-list__declared"
                role="group"
                [attr.aria-label]="'Repositories declaring ' + source.url"
              >
                <span>Declared by</span>
                @for (repo of row.visibleRepositories; track repo.id) {
                  <a class="package-source-list__repo-link" [routerLink]="['/settings/repositories', repo.id]">{{ repo.slug }}</a>
                }
                @if (row.overflowRepositories.length > 0) {
                  <span
                    class="package-source-list__more"
                    role="img"
                    tabindex="0"
                    [attr.aria-label]="row.overflowLabel"
                    [fdTooltip]="row.overflowLabel"
                  >+{{ row.overflowRepositories.length }}</span>
                }
              </div>
            </div>

            <div class="package-source-list__side">
              @if (row.status; as status) {
                <span class="package-source-list__status package-source-list__status--side package-source-list__status--{{ status.tone }} package-source-list__status--{{ status.kind }}">
                  @if (status.kind === 'checking') {<fd-spinner [size]="10" />}{{ status.label }}
                </span>
              }
              @if (source.credential) {
                <button
                  type="button"
                  class="package-source-list__icon-btn package-source-list__edit-btn"
                  [attr.aria-label]="'Replace credential for ' + source.url"
                  [attr.title]="'Replace credential for ' + source.url"
                  [attr.aria-disabled]="busy ? 'true' : null"
                  (click)="_onEdit(source)"
                >
                  <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"
                       stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                    <path d="M11 4H4a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7" />
                    <path d="M18.5 2.5a2.121 2.121 0 0 1 3 3L12 15l-4 1 1-4 9.5-9.5z" />
                  </svg>
                </button>
                <button
                  type="button"
                  class="package-source-list__icon-btn package-source-list__delete-btn"
                  [attr.aria-label]="busy ? 'Removing credential for ' + source.url + '…' : 'Remove credential for ' + source.url"
                  [attr.title]="busy ? 'Removing credential for ' + source.url + '…' : 'Remove credential for ' + source.url"
                  [disabled]="busy"
                  (click)="removeCredential.emit(source)"
                >
                  @if (busy) {
                    <fd-spinner />
                  } @else {
                    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"
                         stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                      <polyline points="3 6 5 6 21 6" />
                      <path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6" />
                      <path d="M10 11v6" />
                      <path d="M14 11v6" />
                      <path d="M9 6V4a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v2" />
                    </svg>
                  }
                </button>
              } @else {
                <button
                  class="package-source-list__btn package-source-list__add-btn"
                  type="button"
                  [attr.aria-label]="'Add credential for ' + source.url"
                  (click)="editCredential.emit(source)"
                >Add credential</button>
              }
            </div>

            @if (row.problem; as problem) {
              <div class="package-source-list__problem" role="group" [attr.aria-label]="'Problem with ' + source.url">
                <p class="package-source-list__problem-text">{{ problem.message }}</p>
                <div class="package-source-list__problem-actions">
                  <button
                    type="button"
                    class="package-source-list__btn package-source-list__btn--primary"
                    [attr.aria-label]="problem.actionLabel + ' for ' + source.url"
                    (click)="editCredential.emit(source)"
                  >{{ problem.actionLabel }}</button>
                </div>
              </div>
            }
          </li>
        }
      </ul>
    }
  `,
  styleUrl: './package-source-list.scss',
})
export class PackageSourceListComponent {
  readonly sources: InputSignal<PackageSource[]> = input<PackageSource[]>([]);
  readonly loading: InputSignal<boolean> = input<boolean>(false);
  readonly error: InputSignal<string | null> = input<string | null>(null);
  readonly removingId: InputSignal<string | null> = input<string | null>(null);
  readonly pendingChecks: InputSignal<ReadonlyMap<string, PendingCheck>> = input<ReadonlyMap<string, PendingCheck>>(new Map());
  readonly targetUrl: InputSignal<string | null> = input<string | null>(null);

  readonly editCredential: OutputEmitterRef<PackageSource> = output<PackageSource>();
  readonly removeCredential: OutputEmitterRef<PackageSource> = output<PackageSource>();
  readonly retry: OutputEmitterRef<void> = output<void>();

  protected readonly anchorId = packageSourceAnchorId;

  protected readonly _rows: Signal<PackageSourceRowView[]> = computed(() => {
    const pendingChecks = this.pendingChecks();
    return [...this.sources()]
      .sort((a, b) => (a.url < b.url ? -1 : a.url > b.url ? 1 : 0))
      .map((source) => {
        const pending = pendingChecks.get(source.id) ?? null;
        const overflowRepositories = source.repositories.slice(MAX_VISIBLE_REPOSITORIES);
        return {
          source,
          pending,
          status: packageSourceStatusTag(source, pending),
          access: packageSourceAccess(source),
          problem: pending === null ? packageSourceProblem(source) : null,
          unreachable: pending === null ? source.unreachable : null,
          visibleRepositories: source.repositories.slice(0, MAX_VISIBLE_REPOSITORIES),
          overflowRepositories,
          overflowLabel: `${overflowRepositories.length} more repositories: ${overflowRepositories.map((r) => r.slug).join(', ')}`,
        };
      });
  });

  protected readonly _unreadableCount: Signal<number> = computed(
    () => this.sources().filter((s) => s.status.kind === 'unreadable').length,
  );

  protected readonly _unreadableSummary: Signal<string> = computed(() => {
    const n = this._unreadableCount();
    return n === 1 ? '1 package source is unreadable.' : `${n} package sources are unreadable.`;
  });

  protected _pendingText(action: PendingCheckAction): string {
    switch (action) {
      case 'saved':
        return 'Credential saved — checking access…';
      case 'removed':
        return 'Credential removed — checking access…';
      default:
        return assertNever(action);
    }
  }

  protected _onEdit(source: PackageSource): void {
    if (this.removingId() === source.id) {
      return;
    }
    this.editCredential.emit(source);
  }
}
