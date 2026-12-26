import { Injectable, Signal, WritableSignal, effect, inject, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { TimeoutError, firstValueFrom } from 'rxjs';
import { timeout } from 'rxjs/operators';
import { extractErrorMessage } from '../../../core/http/extract-error-message';
import { LoadOutcome } from '../../../core/models/load-outcome';
import { DELETE_FAILED_ERROR, DeleteFailure, deleteFailureFrom } from '../delete-failure/delete-failure.model';
import { AccountSummary, AffectedRepository, CreateAccountConflictResponse, CreateAccountRequest, CredentialCreationResult, CredentialUpdateResult, NamespaceConflict, ProviderType, TakeoverValidationResponse, TokenRequirements, TokenValidationResult, UpdateAccountConflictResponse, UpdateAccountRequest, ValidateTokenRequest } from './account.model';
import { ToastService } from '../../../core/services/toast.service';
import { AccountPresenceService } from '../../../core/services/account-presence.service';

const LOAD_ACCOUNTS_ERROR = "Couldn't load accounts.";
const ADD_ACCOUNT_ERROR = "Couldn't add the account. Try again.";
const UPDATE_ACCOUNT_ERROR = "Couldn't update the account. Try again.";
const VALIDATE_TOKEN_ERROR = "Couldn't check the token. Try again.";
const API_BASE = '/api/accounts';
const PROVIDERS_API_BASE = '/api/providers';
const TOAST_ALL_RETAINED = 'Token updated. All repositories retained their access.';
// Backend create/update handlers commit before returning, so a 60s client timeout surfaces
// an error even though the server may have applied the change. A subsequent retry reaches the
// 409-conflict path, which is the recovery mechanism for this failure mode.
const MUTATION_TIMEOUT_MS = 60_000;

const FALLBACK_MESSAGES: ReadonlySet<string> = new Set([ADD_ACCOUNT_ERROR, UPDATE_ACCOUNT_ERROR, DELETE_FAILED_ERROR]);

// A fallback sentence already says what failed, so a prefix would repeat it to a screen reader.
function accountAnnouncement(verb: 'add' | 'update' | 'delete', message: string): string {
  return FALLBACK_MESSAGES.has(message) ? message : `Could not ${verb} account: ${message}`;
}

@Injectable({ providedIn: 'root' })
export class AccountService {
  private readonly _http = inject(HttpClient);
  private readonly _toastService = inject(ToastService);
  private readonly _accountPresence = inject(AccountPresenceService);

  private readonly _accountsSignal: WritableSignal<AccountSummary[]> = signal([]);
  readonly accounts: Signal<AccountSummary[]> = this._accountsSignal.asReadonly();

  private readonly _loadingSignal: WritableSignal<boolean> = signal(false);
  readonly loading: Signal<boolean> = this._loadingSignal.asReadonly();

  private readonly _savingSignal: WritableSignal<boolean> = signal(false);
  readonly saving: Signal<boolean> = this._savingSignal.asReadonly();

  private readonly _deletingAccountIdSignal: WritableSignal<string | null> = signal(null);
  readonly deletingAccountId: Signal<string | null> = this._deletingAccountIdSignal.asReadonly();

  private readonly _validatingSignal: WritableSignal<boolean> = signal(false);
  readonly validating: Signal<boolean> = this._validatingSignal.asReadonly();

  private readonly _saveSuccessSignal: WritableSignal<boolean> = signal(false);
  readonly saveSuccess: Signal<boolean> = this._saveSuccessSignal.asReadonly();

  private readonly _validationResultSignal: WritableSignal<TokenValidationResult | null> = signal(null);
  readonly validationResult: Signal<TokenValidationResult | null> = this._validationResultSignal.asReadonly();

  private readonly _saveErrorSignal: WritableSignal<string | null> = signal(null);
  readonly saveError: Signal<string | null> = this._saveErrorSignal.asReadonly();

  private readonly _deleteFailureSignal: WritableSignal<DeleteFailure | null> = signal(null);
  readonly deleteFailure: Signal<DeleteFailure | null> = this._deleteFailureSignal.asReadonly();

  private readonly _loadErrorSignal: WritableSignal<string | null> = signal(null);
  readonly loadError: Signal<string | null> = this._loadErrorSignal.asReadonly();

  private readonly _validationErrorSignal: WritableSignal<string | null> = signal(null);
  readonly validationError: Signal<string | null> = this._validationErrorSignal.asReadonly();

  private readonly _affectedRepositoriesSignal: WritableSignal<AffectedRepository[] | null> = signal(null);
  readonly affectedRepositories: Signal<AffectedRepository[] | null> = this._affectedRepositoriesSignal.asReadonly();

  private readonly _srAnnouncementSignal: WritableSignal<string> = signal('');
  readonly srAnnouncement: Signal<string> = this._srAnnouncementSignal.asReadonly();

  private readonly _conflictsSignal: WritableSignal<NamespaceConflict[]> = signal([]);
  readonly conflicts: Signal<NamespaceConflict[]> = this._conflictsSignal.asReadonly();

  private readonly _tokenRequirementsCache = new Map<ProviderType, Promise<TokenRequirements>>();

  constructor() {
    effect(() => this._accountPresence.setHasAccounts(this.accounts().length > 0));
  }

  loadAccounts(): Promise<LoadOutcome> {
    this._loadErrorSignal.set(null);
    this._saveSuccessSignal.set(false);
    this._loadingSignal.set(true);

    return new Promise<LoadOutcome>((resolve) => {
      this._http.get<AccountSummary[]>(API_BASE).subscribe({
        next: (accounts) => {
          this._accountsSignal.set(accounts);
          this._loadingSignal.set(false);
          resolve('loaded');
        },
        error: (err: HttpErrorResponse) => {
          console.error(err);
          this._loadErrorSignal.set(extractErrorMessage(err) ?? LOAD_ACCOUNTS_ERROR);
          this._loadingSignal.set(false);
          resolve('failed');
        },
      });
    });
  }

  createAccount(request: CreateAccountRequest): void {
    this._saveErrorSignal.set(null);
    this._saveSuccessSignal.set(false);
    this._affectedRepositoriesSignal.set(null);
    this._conflictsSignal.set([]);
    this._savingSignal.set(true);
    this._srAnnouncementSignal.set('Adding account. Contacting the provider — this may take a few seconds.');

    this._http.post<CredentialCreationResult>(API_BASE, request)
      .pipe(timeout({ each: MUTATION_TIMEOUT_MS }))
      .subscribe({
        next: (result) => {
          this._accountsSignal.update(accounts => [...accounts, result.credential]);
          this._affectedRepositoriesSignal.set(result.affectedRepositories);
          if (result.affectedRepositories.length > 0) {
            this._srAnnouncementSignal.set(
              `Account added. ${result.affectedRepositories.length} repositories affected — review below.`
            );
          } else {
            this._srAnnouncementSignal.set('Account added.');
          }
          this._savingSignal.set(false);
          this._saveSuccessSignal.set(true);
        },
        error: (err: HttpErrorResponse | TimeoutError) => {
          console.error(err);
          if (!(err instanceof TimeoutError)) {
            if (err.status === 409) {
              const body = err.error as CreateAccountConflictResponse;
              if (body?.reason === 'NamespaceConflict' && body?.conflicts?.length > 0) {
                this._conflictsSignal.set(body.conflicts);
                this._srAnnouncementSignal.set(
                  `${body.conflicts.length} namespace conflict${body.conflicts.length === 1 ? '' : 's'} — select namespaces to transfer and retry.`
                );
                this._savingSignal.set(false);
                return;
              }
              const message = body?.message ?? extractErrorMessage(err) ?? ADD_ACCOUNT_ERROR;
              this._saveErrorSignal.set(message);
              this._srAnnouncementSignal.set(accountAnnouncement('add', message));
              this._savingSignal.set(false);
              this._saveSuccessSignal.set(false);
              return;
            }
            if (err.status === 422 && this._isTakeoverValidationResponse(err.error)) {
              const body = err.error as TakeoverValidationResponse;
              const message = `Invalid namespaces for takeover: ${body.invalidNamespaces.join(', ')}.`;
              this._saveErrorSignal.set(message);
              this._srAnnouncementSignal.set(accountAnnouncement('add', message));
              this._savingSignal.set(false);
              this._saveSuccessSignal.set(false);
              return;
            }
          }
          const message = extractErrorMessage(err) ?? ADD_ACCOUNT_ERROR;
          this._saveErrorSignal.set(message);
          this._srAnnouncementSignal.set(accountAnnouncement('add', message));
          this._savingSignal.set(false);
          this._saveSuccessSignal.set(false);
        },
      });
  }

  updateAccount(id: string, request: UpdateAccountRequest): void {
    this._saveErrorSignal.set(null);
    this._saveSuccessSignal.set(false);
    this._affectedRepositoriesSignal.set(null);
    this._savingSignal.set(true);
    this._srAnnouncementSignal.set('Updating account. Contacting the provider — this may take a few seconds.');

    this._http.put<CredentialUpdateResult>(`${API_BASE}/${id}`, request)
      .pipe(timeout({ each: MUTATION_TIMEOUT_MS }))
      .subscribe({
        next: (result) => {
          this._accountsSignal.update(accounts =>
            accounts.map(a => a.id === result.credential.id ? result.credential : a)
          );
          this._affectedRepositoriesSignal.set(result.affectedRepositories);
          if (result.affectedRepositories.length === 0) {
            this._toastService.show(TOAST_ALL_RETAINED);
            this._srAnnouncementSignal.set('Account updated.');
          } else {
            this._srAnnouncementSignal.set(
              `Token updated. ${result.affectedRepositories.length} repositories affected — review below.`
            );
          }
          this._savingSignal.set(false);
          this._saveSuccessSignal.set(true);
        },
        error: (err: HttpErrorResponse | TimeoutError) => {
          console.error(err);
          if (!(err instanceof TimeoutError) && err.status === 409) {
            const body = err.error as UpdateAccountConflictResponse;
            const message = body?.message ?? extractErrorMessage(err) ?? UPDATE_ACCOUNT_ERROR;
            this._saveErrorSignal.set(message);
            this._srAnnouncementSignal.set(accountAnnouncement('update', message));
            this._savingSignal.set(false);
            this._saveSuccessSignal.set(false);
            return;
          }
          const message = extractErrorMessage(err) ?? UPDATE_ACCOUNT_ERROR;
          this._saveErrorSignal.set(message);
          this._srAnnouncementSignal.set(accountAnnouncement('update', message));
          this._savingSignal.set(false);
          this._saveSuccessSignal.set(false);
        },
      });
  }

  clearAffectedRepositories(): void {
    this._affectedRepositoriesSignal.set(null);
    this._srAnnouncementSignal.set('');
  }

  deleteAccount(id: string): void {
    this._deleteFailureSignal.set(null);
    this._deletingAccountIdSignal.set(id);
    this._srAnnouncementSignal.set('Deleting account. Contacting the provider — this may take a few seconds.');

    this._http.delete(`${API_BASE}/${id}`)
      .pipe(timeout({ each: MUTATION_TIMEOUT_MS }))
      .subscribe({
        next: () => {
          this._accountsSignal.update(accounts => accounts.filter(a => a.id !== id));
          this._srAnnouncementSignal.set('Account deleted.');
          this._deletingAccountIdSignal.set(null);
        },
        error: (err: HttpErrorResponse | TimeoutError) => {
          console.error(err);
          const failure = deleteFailureFrom(err);
          this._deleteFailureSignal.set(failure);
          // A refusal is announced once, by the page's alert region listing the blocking issues.
          this._srAnnouncementSignal.set(
            failure.kind === 'refused' ? '' : accountAnnouncement('delete', failure.message)
          );
          this._deletingAccountIdSignal.set(null);
        },
      });
  }

  getTokenRequirements(provider: ProviderType): Promise<TokenRequirements> {
    const cached = this._tokenRequirementsCache.get(provider);
    if (cached !== undefined) {
      return cached;
    }

    const request = firstValueFrom(
      this._http.get<TokenRequirements>(`${PROVIDERS_API_BASE}/${provider.toLowerCase()}/token-requirements`)
    ).catch((err: HttpErrorResponse) => {
      this._tokenRequirementsCache.delete(provider);
      return Promise.reject(err);
    });

    this._tokenRequirementsCache.set(provider, request);
    return request;
  }

  private _isTakeoverValidationResponse(body: unknown): boolean {
    return (
      typeof body === 'object' &&
      body !== null &&
      'invalidNamespaces' in body &&
      Array.isArray((body as TakeoverValidationResponse).invalidNamespaces)
    );
  }

  validateToken(request: ValidateTokenRequest): void {
    this._validationResultSignal.set(null);
    this._validationErrorSignal.set(null);
    this._validatingSignal.set(true);

    this._http.post<TokenValidationResult>(`${API_BASE}/validate-token`, request).subscribe({
      next: (result) => {
        this._validationResultSignal.set(result);
        this._validatingSignal.set(false);
      },
      error: (err: HttpErrorResponse) => {
        console.error(err);
        this._validationErrorSignal.set(extractErrorMessage(err) ?? VALIDATE_TOKEN_ERROR);
        this._validatingSignal.set(false);
      },
    });
  }
}
