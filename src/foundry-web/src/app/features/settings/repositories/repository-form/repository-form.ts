import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  InputSignal,
  OnInit,
  OutputEmitterRef,
  Signal,
  ViewChild,
  WritableSignal,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { AccountSummary } from '../../accounts/account.model';
import { accountOptionLabel } from '../../account-label.util';
import {
  AvailableRepository,
  CreateRepositoryRequest,
  CreateRepositoryResponse,
  RepositorySummary,
  UpdateRepositoryRequest,
} from '../repository.model';
import { SpinnerComponent } from '../../../../shared/components/spinner/spinner';
import { RepositoryAddProgressComponent } from '../repository-add-progress/repository-add-progress';
import { RepositoryAddOutcomeComponent } from '../repository-add-outcome/repository-add-outcome';

const DEFAULT_POLL_INTERVAL_MINUTES = 5;
const SECONDS_PER_MINUTE = 60;
const MIN_POLL_INTERVAL_MINUTES = 1;
const MAX_POLL_INTERVAL_MINUTES = 1440;

const DEFAULT_MAX_CONCURRENT_WORKERS = 1;

/** One path per line; the server trims, drops blanks and duplicates, and validates each entry. */
function parsePaths(text: string): string[] {
  return text.split('\n').map(line => line.trim()).filter(line => line !== '');
}

function sameEntries(left: readonly string[], right: readonly string[]): boolean {
  return left.length === right.length && left.every((entry, i) => entry === right[i]);
}
const MIN_WORKER_LIMIT = 1;
const MAX_WORKER_LIMIT = 20;

@Component({
  selector: 'fd-repository-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [SpinnerComponent, RepositoryAddProgressComponent, RepositoryAddOutcomeComponent],
  template: `
    <div class="repository-form">
      @if (!outcome()) {
        <button
          class="repository-form__cancel-link"
          type="button"
          (click)="cancel.emit()"
        >
          <span aria-hidden="true">←</span> Cancel
        </button>
      }

      <h2 class="repository-form__heading" #formHeading tabindex="-1">
        {{ _isEditMode() ? 'Edit repository' : 'Add repository' }}
      </h2>

      @if (outcome(); as result) {
        <div class="repository-form__outcome" aria-live="polite">
          <h3 class="repository-form__outcome-heading" #outcomeHeading tabindex="-1">
            Added <span class="repository-form__outcome-slug">{{ result.repository.slug }}</span>
          </h3>
          <fd-repository-add-outcome [response]="result" />
          <button
            class="repository-form__save-btn repository-form__done-btn"
            type="button"
            (click)="done.emit()"
          >Done</button>
        </div>
      } @else {
        @if (_isEditMode()) {
          <div class="repository-form__field">
            <span class="repository-form__field-label">Repository</span>
            <span class="repository-form__read-only-slug">{{ repository()!.slug }}</span>
          </div>
          <div class="repository-form__field">
            <span class="repository-form__field-label">Account</span>
            <span class="repository-form__read-only-account">{{ repository()!.accountName }}</span>
          </div>
        } @else {
          <div class="repository-form__field">
            <label class="repository-form__field-label" for="repository-account">Account</label>
            <select
              class="repository-form__select"
              id="repository-account"
              [value]="_selectedAccountId()"
              (change)="onAccountChange($any($event.target).value)"
            >
              <option value="" disabled>Select an account...</option>
              @for (account of accounts(); track account.id) {
                <option [value]="account.id">{{ accountOptionLabel(account) }}</option>
              }
            </select>
          </div>

          @if (_selectedAccountId()) {
            <div class="repository-form__field">
              <label class="repository-form__field-label" for="repository-picker-input">Repository</label>

              @if (loadingAvailable()) {
                <div class="repository-form__picker-loading" role="status">
                  <fd-spinner />
                  Loading repositories...
                </div>
              } @else if (loadAvailableError()) {
                <div class="repository-form__picker-error" role="alert">
                  {{ loadAvailableError() }}
                  <button
                    class="repository-form__picker-retry-btn"
                    type="button"
                    (click)="accountSelected.emit(_selectedAccountId())"
                  >Retry</button>
                </div>
              } @else {
                <div class="repository-form__picker-wrapper">
                  <input
                    class="repository-form__input"
                    type="text"
                    id="repository-picker-input"
                    role="combobox"
                    [attr.aria-expanded]="_pickerOpen()"
                    aria-controls="repository-picker-listbox"
                    [attr.aria-activedescendant]="_activeOptionId()"
                    aria-autocomplete="list"
                    [value]="_repoSlug()"
                    autocomplete="off"
                    (input)="onPickerInput($any($event.target).value)"
                    (click)="openPicker()"
                    (keydown)="onPickerKeydown($event)"
                  />

                  <div
                    class="repository-form__picker-empty-status"
                    [class.sr-only]="_emptyStatusText() === ''"
                    role="status"
                  >{{ _emptyStatusText() }}@if (_showNoClaims()) {
                      <span class="repository-form__picker-empty-status-hint">Add a namespace claim to this account to monitor its repositories.</span>
                    }</div>

                  <ul
                    class="repository-form__picker-listbox"
                    id="repository-picker-listbox"
                    role="listbox"
                    [hidden]="!_pickerOpen()"
                  >
                    @if (_sortedRepositories().length === 0 && _emptyStatusText() === '') {
                      <li class="repository-form__picker-empty">No matching repositories</li>
                    }

                    @if (_pushableCount() === 0 && _unpushableCount() > 0) {
                      <li class="repository-form__picker-notice" role="presentation">
                        No repositories you can push to under this account.
                      </li>
                    }

                    @for (repo of _sortedRepositories(); track repo.slug; let i = $index) {
                      @if (i === _firstUnpushableIndex() && _unpushableCount() > 0) {
                        <li class="repository-form__picker-group-header" role="presentation" aria-hidden="true">
                          No push access ({{ _unpushableCount() }})
                        </li>
                        <li class="repository-form__picker-group-note" role="presentation" aria-hidden="true" id="repo-nopush-note">
                          {{ noPushAccessExplanation() }}
                        </li>
                      }
                      <li
                        class="repository-form__picker-option"
                        [class.repository-form__picker-option--active]="i === _activeOptionIndex()"
                        [class.repository-form__picker-option--disabled]="repo.isMonitored || !repo.canPush"
                        [class.repository-form__picker-option--monitored]="repo.isMonitored"
                        [id]="'repo-option-' + i"
                        role="option"
                        [attr.aria-selected]="(!repo.isMonitored && repo.canPush) && (_repoSlug() === repo.slug)"
                        [attr.aria-disabled]="(repo.isMonitored || !repo.canPush) ? 'true' : null"
                        [attr.aria-describedby]="(!repo.isMonitored && !repo.canPush) ? 'repo-nopush-note' : null"
                        (click)="selectRepo(repo)"
                        (mousedown)="$event.preventDefault()"
                      >
                        <span class="repository-form__picker-option-gutter" aria-hidden="true">
                          @if (repo.isMonitored) {
                            <span class="repository-form__picker-check">✓</span>
                          }
                        </span>
                        <span class="repository-form__picker-option-slug">{{ repo.slug }}</span>
                        @if (repo.isMonitored) {
                          <span class="sr-only">already monitored</span>
                        }
                      </li>
                    }
                  </ul>
                </div>
              }
            </div>
          }
        }

        <div class="repository-form__field">
          <label class="repository-form__field-label" for="repository-poll-interval">
            Poll Interval (minutes)
          </label>
          <input
            class="repository-form__input repository-form__input--narrow"
            type="number"
            id="repository-poll-interval"
            min="1"
            max="1440"
            [value]="_pollIntervalMinutes()"
            (input)="onPollIntervalInput($any($event.target).value)"
          />
        </div>

        <div class="repository-form__field">
          <label class="repository-form__field-label" for="repository-max-workers">
            Max concurrent workers
          </label>
          <input
            class="repository-form__input repository-form__input--narrow"
            type="number"
            id="repository-max-workers"
            min="1"
            max="20"
            step="1"
            aria-describedby="repository-max-workers-hint"
            [value]="_maxConcurrentWorkers()"
            (input)="onMaxConcurrentWorkersInput($any($event.target).value)"
          />
          <span class="repository-form__field-hint" id="repository-max-workers-hint">
            How many workers may run at once for this repository (1–20). Default 1 — one worker at a time.
          </span>
        </div>

        @if (!_isEditMode()) {
          <div class="repository-form__field">
            <div class="repository-form__checkbox-row">
              <input
                class="repository-form__toggle"
                type="checkbox"
                id="repository-apply-branch-rules"
                aria-describedby="repository-apply-branch-rules-hint"
                [checked]="_applyBranchRules()"
                [disabled]="saving()"
                (change)="_applyBranchRules.set($any($event.target).checked)"
              />
              <label class="repository-form__field-label" for="repository-apply-branch-rules">Apply branch rules</label>
            </div>
            <span class="repository-form__field-hint" id="repository-apply-branch-rules-hint">
              If the default branch is missing the rules eligibility requires, Foundry adds them using the account token.
            </span>
          </div>
        }

        <div class="repository-form__field">
          <div class="repository-form__checkbox-row">
            <input
              class="repository-form__toggle"
              type="checkbox"
              id="repository-rebase-after-run"
              aria-describedby="repository-rebase-after-run-hint"
              [checked]="_rebaseAfterRun()"
              [disabled]="saving()"
              (change)="_rebaseAfterRun.set($any($event.target).checked)"
            />
            <label class="repository-form__field-label" for="repository-rebase-after-run">Rebase after run</label>
          </div>
          <span class="repository-form__field-hint" id="repository-rebase-after-run-hint">
            Foundry rebases its pull requests onto the default branch after each run, before marking them ready, and
            before catching up a refused merge.
          </span>
        </div>

        <div class="repository-form__field">
          <div class="repository-form__checkbox-row">
            <input
              class="repository-form__toggle"
              type="checkbox"
              id="repository-review-pull-requests"
              aria-describedby="repository-review-pull-requests-hint"
              [checked]="_reviewPullRequests()"
              [disabled]="saving()"
              (change)="_reviewPullRequests.set($any($event.target).checked)"
            />
            <label class="repository-form__field-label" for="repository-review-pull-requests">Review pull requests</label>
          </div>
          <span class="repository-form__field-hint" id="repository-review-pull-requests-hint">
            When every check passes, the review role reviews the pull request before Foundry merges it or hands it to you. If the review can't finish, the issue waits in your review.
          </span>
        </div>

        <div class="repository-form__field">
          <div class="repository-form__checkbox-row">
            <input
              class="repository-form__toggle"
              type="checkbox"
              id="repository-merge-when-checks-pass"
              aria-describedby="repository-merge-when-checks-pass-hint"
              [checked]="_mergeWhenChecksPass()"
              [disabled]="saving()"
              (change)="_mergeWhenChecksPass.set($any($event.target).checked)"
            />
            <label class="repository-form__field-label" for="repository-merge-when-checks-pass">Merge when checks pass</label>
          </div>
          <span class="repository-form__field-hint" id="repository-merge-when-checks-pass-hint">
            When every check passes, Foundry merges the pull request it opened. This is Foundry's own merge, not the provider's auto-merge. If the merge can't go through, the issue waits in review.
          </span>
        </div>

        <div class="repository-form__field">
          <label class="repository-form__field-label" for="repository-person-merged-paths">Paths only you merge</label>
          <textarea
            class="repository-form__textarea"
            id="repository-person-merged-paths"
            rows="6"
            wrap="off"
            spellcheck="false"
            autocapitalize="off"
            autocorrect="off"
            aria-describedby="repository-person-merged-paths-hint"
            placeholder="workers/entrypoint.sh&#10;deploy/"
            [value]="_personMergedPathsText()"
            [disabled]="saving()"
            (input)="_personMergedPathsText.set($any($event.target).value)"
          ></textarea>
          <span class="repository-form__field-hint" id="repository-person-merged-paths-hint">
            Foundry leaves a pull request that changes one of these to you, even when every check passes. One path per line, from the repository root. End a directory with /.
          </span>
        </div>

        @if (_isEditMode()) {
          <div class="repository-form__field">
            <div class="repository-form__checkbox-row">
              <input
                class="repository-form__toggle"
                type="checkbox"
                id="repository-active"
                aria-describedby="repository-active-hint"
                [checked]="_isActive()"
                (change)="_isActive.set($any($event.target).checked)"
              />
              <label class="repository-form__field-label" for="repository-active">Monitor this repository</label>
            </div>
            <span class="repository-form__field-hint" id="repository-active-hint">
              Turn this off to pause all issue detection for this repository. Scheduled polls stop and webhook deliveries are ignored. Issues already queued still run and open pull requests. To use webhooks, leave this on: polling then slows to the backstop interval.
            </span>
          </div>
        }

        @if (saving() && !_isEditMode()) {
          <fd-repository-add-progress />
        }

        <div class="repository-form__save-error" role="alert">
          @if (saveError()) {
            {{ saveError() }}
          }
        </div>

        <button
          class="repository-form__save-btn"
          type="button"
          [disabled]="!_canSave()"
          (click)="onSave()"
        >Save</button>
      }
    </div>
  `,
  styleUrl: './repository-form.scss',
})
export class RepositoryFormComponent implements OnInit {
  protected readonly accountOptionLabel = accountOptionLabel;

  readonly repository: InputSignal<RepositorySummary | null> = input<RepositorySummary | null>(null);
  readonly accounts: InputSignal<AccountSummary[]> = input<AccountSummary[]>([]);
  readonly availableRepositories: InputSignal<AvailableRepository[]> = input<AvailableRepository[]>([]);
  readonly loadingAvailable: InputSignal<boolean> = input<boolean>(false);
  readonly loadAvailableError: InputSignal<string | null> = input<string | null>(null);
  readonly saving: InputSignal<boolean> = input<boolean>(false);
  readonly saveError: InputSignal<string | null> = input<string | null>(null);
  readonly hasClaims: InputSignal<boolean> = input<boolean>(false);
  readonly noPushAccessExplanation: InputSignal<string> = input<string>('');
  /** The create response to present as an outcome checklist (create mode only). */
  readonly outcome: InputSignal<CreateRepositoryResponse | null> = input<CreateRepositoryResponse | null>(null);

  readonly save: OutputEmitterRef<CreateRepositoryRequest | UpdateRepositoryRequest> =
    output<CreateRepositoryRequest | UpdateRepositoryRequest>();
  readonly cancel: OutputEmitterRef<void> = output<void>();
  readonly accountSelected: OutputEmitterRef<string> = output<string>();
  readonly done: OutputEmitterRef<void> = output<void>();

  @ViewChild('formHeading') readonly formHeading?: ElementRef<HTMLElement>;
  @ViewChild('outcomeHeading') readonly outcomeHeading?: ElementRef<HTMLElement>;

  private readonly _injector = inject(Injector);

  protected readonly _isEditMode: Signal<boolean> = computed(() => this.repository() !== null);

  protected readonly _selectedAccountId: WritableSignal<string> = signal('');
  protected readonly _repoSlug: WritableSignal<string> = signal('');
  protected readonly _pollIntervalMinutes: WritableSignal<number | ''> = signal(DEFAULT_POLL_INTERVAL_MINUTES);
  protected readonly _maxConcurrentWorkers: WritableSignal<number | ''> = signal(DEFAULT_MAX_CONCURRENT_WORKERS);
  protected readonly _isActive: WritableSignal<boolean> = signal(true);
  protected readonly _applyBranchRules: WritableSignal<boolean> = signal(true);
  protected readonly _rebaseAfterRun: WritableSignal<boolean> = signal(true);
  protected readonly _mergeWhenChecksPass: WritableSignal<boolean> = signal(false);
  protected readonly _reviewPullRequests: WritableSignal<boolean> = signal(true);
  protected readonly _personMergedPathsText: WritableSignal<string> = signal('');
  protected readonly _pickerOpen: WritableSignal<boolean> = signal(false);
  protected readonly _activeOptionIndex: WritableSignal<number> = signal(-1);
  protected readonly _filterText: WritableSignal<string> = signal('');

  protected readonly _filteredRepositories: Signal<AvailableRepository[]> = computed(() => {
    const filter = this._filterText().toLowerCase();
    if (!filter) {
      return this.availableRepositories();
    }
    return this.availableRepositories().filter(r => r.slug.toLowerCase().includes(filter));
  });

  protected readonly _sortedRepositories: Signal<AvailableRepository[]> = computed(() => {
    const filtered = this._filteredRepositories();
    const pushable = filtered.filter(r => r.canPush);
    const unpushable = filtered.filter(r => !r.canPush);
    return [...pushable, ...unpushable];
  });

  protected readonly _pushableCount: Signal<number> = computed(() =>
    this._sortedRepositories().filter(r => r.canPush).length
  );

  protected readonly _unpushableCount: Signal<number> = computed(() =>
    this._sortedRepositories().filter(r => !r.canPush).length
  );

  protected readonly _firstUnpushableIndex: Signal<number> = computed(() =>
    this._pushableCount()
  );

  protected readonly _showNoClaims: Signal<boolean> = computed(
    () => this._pickerOpen() && !this.hasClaims()
  );

  protected readonly _emptyStatusText: Signal<string> = computed(() => {
    if (!this._pickerOpen()) {
      return '';
    }
    if (!this.hasClaims()) {
      return 'This account has no claimed namespaces.';
    }
    if (this.availableRepositories().length === 0) {
      return "No repositories under this account's claimed namespaces.";
    }
    return '';
  });

  protected readonly _activeOptionId: Signal<string | null> = computed(() => {
    const index = this._activeOptionIndex();
    if (index < 0) {
      return null;
    }
    return `repo-option-${index}`;
  });

  private readonly _updateRequest: Signal<UpdateRepositoryRequest> = computed(() => {
    const minutes = this._pollIntervalMinutes();
    const workers = this._maxConcurrentWorkers();
    return {
      pollIntervalSeconds: minutes === '' ? null : minutes * SECONDS_PER_MINUTE,
      isActive: this._isActive(),
      maxConcurrentWorkers: workers === '' ? DEFAULT_MAX_CONCURRENT_WORKERS : Math.trunc(workers),
      rebaseAfterRun: this._rebaseAfterRun(),
      mergeWhenChecksPass: this._mergeWhenChecksPass(),
      reviewPullRequests: this._reviewPullRequests(),
      personMergedPaths: parsePaths(this._personMergedPathsText()),
    };
  });

  private readonly _isEditDirty: Signal<boolean> = computed(() => {
    const saved = this.repository();
    if (saved === null) {
      return false;
    }
    const request = this._updateRequest();
    return request.pollIntervalSeconds !== saved.pollIntervalSeconds
      || request.maxConcurrentWorkers !== saved.maxConcurrentWorkers
      || request.isActive !== saved.isActive
      || request.rebaseAfterRun !== saved.rebaseAfterRun
      || request.mergeWhenChecksPass !== saved.mergeWhenChecksPass
      || request.reviewPullRequests !== saved.reviewPullRequests
      || !sameEntries(request.personMergedPaths ?? [], saved.personMergedPaths ?? []);
  });

  protected readonly _canSave: Signal<boolean> = computed(() => {
    if (this.saving()) {
      return false;
    }
    const interval = this._pollIntervalMinutes();
    if (interval !== '' && (interval < MIN_POLL_INTERVAL_MINUTES || interval > MAX_POLL_INTERVAL_MINUTES)) {
      return false;
    }
    const workers = this._maxConcurrentWorkers();
    if (workers !== '' && (workers < MIN_WORKER_LIMIT || workers > MAX_WORKER_LIMIT)) {
      return false;
    }
    if (this._isEditMode()) {
      return this._isEditDirty();
    }
    return !!this._selectedAccountId() && !!this._repoSlug();
  });

  constructor() {
    afterNextRender(() => {
      this.formHeading?.nativeElement.focus();
    });

    effect(() => {
      this._filteredRepositories();
      this._activeOptionIndex.set(-1);
    });

    // The Save button disappears when the outcome replaces the form — move focus to the outcome.
    effect(() => {
      if (this.outcome() !== null) {
        afterNextRender(() => this.outcomeHeading?.nativeElement.focus(), { injector: this._injector });
      }
    });
  }

  ngOnInit(): void {
    const repo = this.repository();
    if (repo !== null) {
      const minutes = repo.pollIntervalSeconds !== null
        ? repo.pollIntervalSeconds / SECONDS_PER_MINUTE
        : '';
      this._pollIntervalMinutes.set(minutes);
      this._maxConcurrentWorkers.set(repo.maxConcurrentWorkers ?? DEFAULT_MAX_CONCURRENT_WORKERS);
      this._isActive.set(repo.isActive);
      this._rebaseAfterRun.set(repo.rebaseAfterRun ?? true);
      this._mergeWhenChecksPass.set(repo.mergeWhenChecksPass ?? false);
      this._reviewPullRequests.set(repo.reviewPullRequests ?? true);
      this._personMergedPathsText.set((repo.personMergedPaths ?? []).join('\n'));
    }
  }

  onAccountChange(accountId: string): void {
    this._selectedAccountId.set(accountId);
    this._repoSlug.set('');
    this._filterText.set('');
    this._pickerOpen.set(false);
    this.accountSelected.emit(accountId);
  }

  onPickerInput(value: string): void {
    this._repoSlug.set(value);
    this._filterText.set(value);
    this._pickerOpen.set(true);
    this._activeOptionIndex.set(-1);
  }

  openPicker(): void {
    this._pickerOpen.set(true);
  }

  onPickerKeydown(event: KeyboardEvent): void {
    const sorted = this._sortedRepositories();
    const current = this._activeOptionIndex();

    if (event.key === 'ArrowDown') {
      event.preventDefault();
      this._pickerOpen.set(true);
      const next = this._nextSelectableIndex(sorted, current, 1);
      if (next !== -1) {
        this._activeOptionIndex.set(next);
      }
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      const next = this._nextSelectableIndex(sorted, current, -1);
      this._activeOptionIndex.set(next);
    } else if (event.key === 'Enter') {
      event.preventDefault();
      if (current >= 0 && current < sorted.length) {
        this.selectRepo(sorted[current]);
      }
    } else if (event.key === 'Escape') {
      this._pickerOpen.set(false);
      this._activeOptionIndex.set(-1);
    }
  }

  private _nextSelectableIndex(repos: AvailableRepository[], from: number, direction: 1 | -1): number {
    let i = from + direction;
    while (i >= 0 && i < repos.length) {
      if (!repos[i].isMonitored && repos[i].canPush) {
        return i;
      }
      i += direction;
    }
    return -1;
  }

  selectRepo(repo: AvailableRepository): void {
    if (repo.isMonitored || !repo.canPush) {
      return;
    }
    this._repoSlug.set(repo.slug);
    this._filterText.set('');
    this._pickerOpen.set(false);
    this._activeOptionIndex.set(-1);
  }

  onPollIntervalInput(value: string): void {
    if (value === '') {
      this._pollIntervalMinutes.set('');
    } else {
      this._pollIntervalMinutes.set(Number(value));
    }
  }

  onMaxConcurrentWorkersInput(value: string): void {
    if (value === '') {
      this._maxConcurrentWorkers.set('');
    } else {
      this._maxConcurrentWorkers.set(Number(value));
    }
  }

  onSave(): void {
    const request = this._updateRequest();
    if (this._isEditMode()) {
      this.save.emit(request);
      return;
    }
    const create: CreateRepositoryRequest = {
      slug: this._repoSlug(),
      pollIntervalSeconds: request.pollIntervalSeconds,
      maxConcurrentWorkers: request.maxConcurrentWorkers,
      applyBranchRules: this._applyBranchRules(),
      rebaseAfterRun: request.rebaseAfterRun,
      mergeWhenChecksPass: request.mergeWhenChecksPass,
      reviewPullRequests: request.reviewPullRequests,
      personMergedPaths: request.personMergedPaths,
    };
    this.save.emit(create);
  }
}
