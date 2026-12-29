import {
  ChangeDetectionStrategy,
  Component,
  OnInit,
  Signal,
  WritableSignal,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { SettingsService } from '../../../core/services/settings.service';
import { AccountService } from '../accounts/account.service';
import { RepositoryService } from '../repositories/repository.service';
import { UnsavedChanges } from '../guards/unsaved-changes.guard';

/** The select's value for "no Foundry repository"; a repository id is a GUID, so it cannot clash. */
const NONE = '';

interface RepositoryOption {
  readonly id: string;
  readonly label: string;
}

/**
 * Self-improvement: whether the improvement roles (postmortem, retrospective) run and raise
 * suggestions, and which monitored repository holds Foundry's own source. Each setting saves on its
 * own, like the other settings sections.
 */
@Component({
  selector: 'fd-settings-self-improvement',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="general-settings">
      <section class="general-settings__section">
        <h2 class="general-settings__section-title">Self-improvement</h2>
        <p class="general-settings__section-description">
          The postmortem and retrospective roles review finished work and raise suggestions for
          improving Foundry and the monitored repositories. Review them on the Suggestions tab.
        </p>

        <div class="general-settings__form">
          <label class="general-settings__checkbox-label" for="selfImprovementEnabled">
            <input
              type="checkbox"
              role="switch"
              id="selfImprovementEnabled"
              [checked]="_enabledValue()"
              (change)="_enabledValue.set($any($event.target).checked)"
              [attr.disabled]="settingsService.savingSelfImprovement() || null"
              aria-describedby="self-improvement-hint self-improvement-error"
            />
            Self-improvement
          </label>
          <span id="self-improvement-hint" class="general-settings__field-hint"
            >When on, the improvement roles run after finished issues and weekly once the dispatch
            queue is quiet.</span
          >
        </div>

        <div class="general-settings__save-footer">
          <div id="self-improvement-error" role="alert" class="general-settings__save-error">{{ settingsService.saveSelfImprovementError() ?? '' }}</div>
          <div role="status" class="general-settings__save-success">{{ settingsService.saveSelfImprovementSuccess() ? 'Self-improvement setting saved successfully' : '' }}</div>

          <button
            class="general-settings__save-btn"
            type="button"
            aria-label="Save self-improvement setting"
            [disabled]="settingsService.savingSelfImprovement() || !_isEnabledDirty()"
            (click)="saveEnabled()"
          >
            {{ settingsService.savingSelfImprovement() ? 'Saving…' : 'Save' }}
          </button>
        </div>
      </section>

      <section class="general-settings__section">
        <h2 class="general-settings__section-title">Foundry repository</h2>
        <p class="general-settings__section-description">
          The monitored repository that holds Foundry's own source. Suggestions for Foundry are
          filed there.
        </p>

        <div class="general-settings__form">
          <div class="general-settings__field">
            <label class="general-settings__field-label" for="foundryRepositoryId"
              >Foundry repository</label
            >
            <select
              class="general-settings__select-input"
              id="foundryRepositoryId"
              [value]="_repositoryValue()"
              (change)="_repositoryValue.set($any($event.target).value)"
              [attr.disabled]="settingsService.savingFoundryRepository() || null"
              aria-describedby="foundry-repository-hint foundry-repository-error"
            >
              <option [value]="none" [selected]="_repositoryValue() === none">None</option>
              @for (option of _repositoryOptions(); track option.id) {
                <option [value]="option.id" [selected]="_repositoryValue() === option.id">
                  {{ option.label }}
                </option>
              }
            </select>
            <span id="foundry-repository-hint" class="general-settings__field-hint">{{
              _repositoryHint()
            }}</span>
          </div>
        </div>

        <div class="general-settings__save-footer">
          <div id="foundry-repository-error" role="alert" class="general-settings__save-error">{{ settingsService.saveFoundryRepositoryError() ?? '' }}</div>
          <div role="status" class="general-settings__save-success">{{ settingsService.saveFoundryRepositorySuccess() ? 'Foundry repository saved successfully' : '' }}</div>

          <button
            class="general-settings__save-btn"
            type="button"
            aria-label="Save Foundry repository"
            [disabled]="settingsService.savingFoundryRepository() || !_isRepositoryDirty()"
            (click)="saveRepository()"
          >
            {{ settingsService.savingFoundryRepository() ? 'Saving…' : 'Save' }}
          </button>
        </div>
      </section>
    </div>
  `,
  styleUrl: './settings-self-improvement.scss',
})
export class SettingsSelfImprovementComponent implements OnInit, UnsavedChanges {
  protected readonly settingsService = inject(SettingsService);
  private readonly _accounts = inject(AccountService);
  private readonly _repositories = inject(RepositoryService);

  protected readonly none = NONE;

  protected readonly _enabledValue: WritableSignal<boolean> = signal(false);
  protected readonly _repositoryValue: WritableSignal<string> = signal(NONE);
  private _enabledInitialized = false;
  private _repositoryInitialized = false;

  private readonly _savedEnabled: Signal<boolean | null> = computed(() => {
    const settings = this.settingsService.settings();
    return settings === null ? null : (settings.selfImprovementEnabled ?? false);
  });

  private readonly _savedRepository: Signal<string | null> = computed(() => {
    const settings = this.settingsService.settings();
    return settings === null ? null : (settings.foundryRepositoryId ?? NONE);
  });

  protected readonly _isEnabledDirty: Signal<boolean> = computed(() => {
    const saved = this._savedEnabled();
    return saved !== null && this._enabledValue() !== saved;
  });

  protected readonly _isRepositoryDirty: Signal<boolean> = computed(() => {
    const saved = this._savedRepository();
    return saved !== null && this._repositoryValue() !== saved;
  });

  /** The monitored repositories, plus the saved one when it is no longer among them. */
  protected readonly _repositoryOptions: Signal<readonly RepositoryOption[]> = computed(() => {
    const options: RepositoryOption[] = this._repositories
      .repositories()
      .map((r) => ({ id: r.id, label: r.slug }));
    const saved = this._savedRepository();
    if (saved !== null && saved !== NONE && !options.some((o) => o.id === saved)) {
      options.push({ id: saved, label: 'Unknown repository' });
    }
    return options;
  });

  protected readonly _repositoryHint: Signal<string> = computed(() =>
    this._accounts.loadError() !== null || this._repositories.loadError() !== null
      ? 'The monitored repositories could not be loaded; only the current choice is listed.'
      : 'Choose None when Foundry’s source is not among the monitored repositories.',
  );

  constructor() {
    effect(() => {
      const saved = this._savedEnabled();
      if (saved !== null && !this._enabledInitialized) {
        this._enabledInitialized = true;
        this._enabledValue.set(saved);
      }
    });

    effect(() => {
      const saved = this._savedRepository();
      if (saved !== null && !this._repositoryInitialized) {
        this._repositoryInitialized = true;
        this._repositoryValue.set(saved);
      }
    });
  }

  ngOnInit(): void {
    void this._loadRepositories();
  }

  hasUnsavedChanges(): boolean {
    return this._isEnabledDirty() || this._isRepositoryDirty();
  }

  saveEnabled(): void {
    this.settingsService.updateSelfImprovement(this._enabledValue());
  }

  saveRepository(): void {
    const value = this._repositoryValue();
    this.settingsService.updateFoundryRepository(value === NONE ? null : value);
  }

  private async _loadRepositories(): Promise<void> {
    if ((await this._accounts.loadAccounts()) === 'failed') {
      return;
    }
    await this._repositories.loadAllRepositories(this._accounts.accounts().map((a) => a.id));
  }
}
