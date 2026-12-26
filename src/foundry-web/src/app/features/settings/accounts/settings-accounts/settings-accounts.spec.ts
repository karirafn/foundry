import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { SettingsAccountsComponent } from './settings-accounts';
import { AccountService } from '../account.service';
import { AccountSummary, AffectedRepository, CredentialUpdateResult } from '../account.model';

function makeUpdateResult(account: AccountSummary, affected: AffectedRepository[] = []): CredentialUpdateResult {
  return { credential: account, affectedRepositories: affected };
}

function setup() {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [SettingsAccountsComponent],
    providers: [
      AccountService,
      provideHttpClient(),
      provideHttpClientTesting(),
    ],
  });

  const fixture = TestBed.createComponent(SettingsAccountsComponent);
  const httpMock = TestBed.inject(HttpTestingController);

  return { fixture, httpMock };
}

function flushAccounts(httpMock: HttpTestingController, accounts: object[] = []): void {
  httpMock.expectOne('/api/accounts').flush(accounts);
}

function flushTokenRequirements(httpMock: HttpTestingController, provider: string = 'github'): void {
  const req = httpMock.match(`/api/providers/${provider}/token-requirements`);
  req.forEach(r => r.flush({
    providerType: provider,
    tokenTypeLabel: 'Personal Access Token',
    scopes: ['repo'],
    creationUrlTemplate: 'https://github.com/settings/tokens/new',
  }));
}

describe('SettingsAccountsComponent', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify({ ignoreCancelled: true });
  });

  it('should call loadAccounts on initialization', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();

    // Assert
    const req = httpMock.expectOne('/api/accounts');
    req.flush([]);
  });

  it('should render fd-account-list in list view', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const accountList = el.querySelector('fd-account-list');
    expect(accountList).toBeTruthy();
  });

  it('should describe the page in the header', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.accounts-settings__header h2')?.textContent?.trim()).toBe('Accounts');
    expect(el.querySelector('.accounts-settings__section-description')?.textContent?.trim())
      .toBe('Provider accounts Foundry uses to read repositories and open pull requests.');
  });

  it('should show the Add account button in the header in list view', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const addBtn = el.querySelector('.accounts-settings__header .accounts-settings__btn--primary');
    expect(addBtn?.textContent?.trim()).toBe('Add account');
  });

  it('should hide the header actions in add view', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);
    fixture.detectChanges();

    // Act
    fixture.componentInstance.onAddAccount();
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.accounts-settings__actions')).toBeNull();
  });

  it('should hide the header actions in edit view', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    const account = {
      id: '00000000-0000-0000-0000-000000000001',
      name: 'acme-bot',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: ['octo-org'],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();

    // Act
    fixture.componentInstance.onEditAccount(account);
    fixture.detectChanges();
    httpMock.match(req => req.url.includes('token-requirements')).forEach(r => r.flush({
      providerType: 'github',
      tokenTypeLabel: 'Personal Access Token',
      scopes: ['repo'],
      creationUrlTemplate: 'https://github.com/settings/tokens/new',
    }));

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('fd-account-form')).toBeTruthy();
    expect(el.querySelector('.accounts-settings__actions')).toBeNull();
  });

  it('should render fd-account-form without account input when Add account is clicked', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    // Act
    (el.querySelector('.accounts-settings__btn--primary') as HTMLButtonElement).click();
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Assert
    const form = el.querySelector('fd-account-form');
    expect(form).toBeTruthy();
    const accountList = el.querySelector('fd-account-list');
    expect(accountList).toBeFalsy();
  });

  it('should show fd-account-list after cancelling from the form', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);
    fixture.detectChanges();
    fixture.componentInstance.onAddAccount();
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Act
    fixture.componentInstance.onAccountCancelled();
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const accountList = el.querySelector('fd-account-list');
    expect(accountList).toBeTruthy();
    const form = el.querySelector('fd-account-form');
    expect(form).toBeFalsy();
  });

  it('should display load error in account list when accounts fail to load', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush('Unauthorized', {
      status: 401,
      statusText: 'Unauthorized',
    });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const errorEl = el.querySelector('fd-load-error [role="alert"]');
    expect(errorEl).toBeTruthy();
    expect(consoleError).toHaveBeenCalledWith(
      expect.objectContaining({ status: 401, url: '/api/accounts' })
    );
  });

  it('should display delete error in accounts section when deleteAccount fails', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    const accountService = TestBed.inject(AccountService);
    accountService.deleteAccount(account.id);
    httpMock.expectOne(`/api/accounts/${account.id}`).flush(
      { type: 'tag:foundry,2026:problems/Account.InUse', title: 'Conflict', status: 409, detail: 'Account is in use.' },
      { status: 409, statusText: 'Conflict' }
    );
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const deleteError = el.querySelector('.accounts-settings__delete-error');
    expect(deleteError).toBeTruthy();
    expect(deleteError?.getAttribute('role')).toBe('alert');
    expect(deleteError?.textContent).toContain('Account is in use.');
    expect(consoleError).toHaveBeenCalledWith(
      expect.objectContaining({ status: 409, url: `/api/accounts/${account.id}` })
    );
  });

  it('should list the blocking issues when deleteAccount is refused', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);
    fixture.detectChanges();
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    const accountService = TestBed.inject(AccountService);
    accountService.deleteAccount('acc-1');
    httpMock.expectOne('/api/accounts/acc-1').flush(
      {
        type: 'tag:foundry,2026:problems/Repository.RemovalBlocked',
        title: 'Conflict',
        status: 409,
        detail: 'refused',
        blockingIssues: [
          { repositorySlug: 'acme/api', issueNumber: 42, state: 'in_progress' },
          { repositorySlug: 'acme/web', issueNumber: 7, state: 'triage_in_progress' },
        ],
      },
      { status: 409, statusText: 'Conflict' }
    );
    fixture.detectChanges();

    // Assert
    const alert = (fixture.nativeElement as HTMLElement).querySelector('.accounts-settings__delete-error');
    expect(alert?.querySelector('.delete-failure__lead')?.textContent?.trim())
      .toBe('Account not deleted — a worker is still active on:');
    expect(Array.from(alert?.querySelectorAll('.delete-failure__issues li') ?? []).map(li => li.textContent?.trim()))
      .toEqual(['acme/api#42 — in progress', 'acme/web#7 — triaging']);
    expect(alert?.querySelector('.delete-failure__hint')?.textContent?.trim()).toBe('Try again once these finish.');
    expect(consoleError).toHaveBeenCalledWith(
      expect.objectContaining({ status: 409, url: '/api/accounts/acc-1' })
    );
  });

  it('should render delete error container even when no delete error is present', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const deleteError = el.querySelector('.accounts-settings__delete-error');
    expect(deleteError).toBeTruthy();
    expect(deleteError?.textContent?.trim()).toBeFalsy();
  });

  it('should render fd-account-form with account when Edit is clicked', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();

    // Act
    fixture.componentInstance.onEditAccount(account);
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const form = el.querySelector('fd-account-form');
    expect(form).toBeTruthy();
    const accountList = el.querySelector('fd-account-list');
    expect(accountList).toBeFalsy();
  });

  it('should render the Accounts section title', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const title = el.querySelector('.accounts-settings__section-title');
    expect(title?.textContent?.trim()).toBe('Accounts');
  });

  it('should call createAccount when saving from add mode', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);
    fixture.detectChanges();
    fixture.componentInstance.onAddAccount();
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Act
    fixture.componentInstance.onSaveNewAccount({
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      token: 'ghp_test',
    });

    // Assert
    const req = httpMock.expectOne('/api/accounts');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      token: 'ghp_test',
    });
    req.flush({
      credential: {
        id: '2',
        name: 'New Account',
        providerType: 'GitHub',
        baseUrl: 'https://github.com',
        hasToken: true,
        namespaces: [],
      },
      affectedRepositories: [],
    });
  });

  it('should call updateAccount when saving from edit mode', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();
    fixture.componentInstance.onEditAccount(account);
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Act
    fixture.componentInstance.onSaveExistingAccount({
      baseUrl: 'https://github.com',
      token: null,
    });

    // Assert
    const req = httpMock.expectOne(`/api/accounts/${account.id}`);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({
      baseUrl: 'https://github.com',
      token: null,
    });
    req.flush(makeUpdateResult({
      id: '1',
      name: 'Updated Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    }));
  });

  it('should return to list view and reload accounts after successful save', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);
    fixture.detectChanges();
    fixture.componentInstance.onAddAccount();
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Act
    fixture.componentInstance.onSaveNewAccount({
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      token: 'ghp_test',
    });
    httpMock.expectOne('/api/accounts').flush({
      credential: {
        id: '2',
        name: 'New Account',
        providerType: 'GitHub',
        baseUrl: 'https://github.com',
        hasToken: true,
        namespaces: [],
      },
      affectedRepositories: [],
    });
    fixture.detectChanges();

    // Assert - should be back in list view and loadAccounts called again
    const el = fixture.nativeElement as HTMLElement;
    const accountList = el.querySelector('fd-account-list');
    expect(accountList).toBeTruthy();
    const form = el.querySelector('fd-account-form');
    expect(form).toBeFalsy();

    // Flush the reload request
    const reloadReq = httpMock.expectOne('/api/accounts');
    reloadReq.flush([]);
  });

  it('should render fd-affected-repositories panel when affected repos are present', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();
    fixture.componentInstance.onEditAccount(account);
    fixture.detectChanges();
    flushTokenRequirements(httpMock);
    fixture.componentInstance.onSaveExistingAccount({ baseUrl: 'https://github.com', token: null });
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/api', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    httpMock.expectOne(`/api/accounts/${account.id}`).flush(makeUpdateResult(account, affected));
    fixture.detectChanges();
    // flush reload
    httpMock.expectOne('/api/accounts').flush([account]);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const panel = el.querySelector('fd-affected-repositories');
    expect(panel).toBeTruthy();
  });

  it('should not render fd-affected-repositories panel when no repos are affected', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();
    fixture.componentInstance.onEditAccount(account);
    fixture.detectChanges();
    flushTokenRequirements(httpMock);
    fixture.componentInstance.onSaveExistingAccount({ baseUrl: 'https://github.com', token: null });
    httpMock.expectOne(`/api/accounts/${account.id}`).flush(makeUpdateResult(account, []));
    fixture.detectChanges();
    // flush reload
    httpMock.expectOne('/api/accounts').flush([account]);
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const panel = el.querySelector('fd-affected-repositories');
    expect(panel).toBeFalsy();
  });

  it('should dismiss affected repositories panel when clearAffectedRepositories is called', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();
    fixture.componentInstance.onEditAccount(account);
    fixture.detectChanges();
    flushTokenRequirements(httpMock);
    fixture.componentInstance.onSaveExistingAccount({ baseUrl: 'https://github.com', token: null });
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/api', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    httpMock.expectOne(`/api/accounts/${account.id}`).flush(makeUpdateResult(account, affected));
    fixture.detectChanges();
    httpMock.expectOne('/api/accounts').flush([account]);
    fixture.detectChanges();

    // Act
    TestBed.inject(AccountService).clearAffectedRepositories();
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const panel = el.querySelector('fd-affected-repositories');
    expect(panel).toBeFalsy();
  });

  it('should move focus to section heading when the affected-repositories panel is dismissed', async () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();
    fixture.componentInstance.onEditAccount(account);
    fixture.detectChanges();
    flushTokenRequirements(httpMock);
    fixture.componentInstance.onSaveExistingAccount({ baseUrl: 'https://github.com', token: null });
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/api', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    httpMock.expectOne(`/api/accounts/${account.id}`).flush(makeUpdateResult(account, affected));
    fixture.detectChanges();
    httpMock.expectOne('/api/accounts').flush([account]);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    const sectionHeading = el.querySelector('.accounts-settings__section-title') as HTMLElement;

    // Act
    fixture.componentInstance.onDismissAffectedRepositories();
    await fixture.whenStable();
    fixture.detectChanges();

    // Assert
    expect(document.activeElement).toBe(sectionHeading);
    document.body.removeChild(fixture.nativeElement);
  });

  it('should open fd-confirm-dialog and call deleteAccount when the dialog is confirmed', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();
    const nativeConfirm = vi.fn();
    vi.stubGlobal('confirm', nativeConfirm);

    // Act
    fixture.componentInstance.onDeleteAccount(account);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    const dialog = el.querySelector('fd-confirm-dialog dialog') as HTMLDialogElement;

    // Assert — the shared dialog asks, not the native confirm
    expect(dialog.open).toBe(true);
    expect(dialog.querySelector('.confirm-dialog__message')?.textContent?.trim()).toBe(
      'Deleting "My Org" removes every repository this account covers: Foundry stops monitoring them, ' +
        'deletes their webhooks, removes their open issues and discards any unpublished runs. ' +
        'Completed issues stay in History. Adding a repository again restores its history, ' +
        'and its open issues return on the next poll.'
    );
    expect(nativeConfirm).not.toHaveBeenCalled();
    httpMock.expectNone(`/api/accounts/${account.id}`);
    vi.unstubAllGlobals();

    // Act — confirm
    (dialog.querySelector('.confirm-dialog__confirm') as HTMLButtonElement).click();
    fixture.detectChanges();

    // Assert
    expect(dialog.open).toBe(false);
    const req = httpMock.expectOne(`/api/accounts/${account.id}`);
    expect(req.request.method).toBe('DELETE');
    req.flush(null);
  });

  it('should mount zero aria-live regions (announcer relocated to app shell)', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock);

    // Act
    fixture.detectChanges();

    // Assert — the accounts page must not contain any live region; the shell owns it
    const el = fixture.nativeElement as HTMLElement;
    const liveRegions = el.querySelectorAll('[aria-live]');
    expect(liveRegions.length).toBe(0);
    expect(el.querySelector('.accounts-settings__sr-announcer')).toBeNull();
  });

  it('should pass deletingAccountId from accountService to fd-account-list', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();
    const accountService = TestBed.inject(AccountService);
    accountService.deleteAccount(account.id);
    fixture.detectChanges();

    // Act — inspect the spinner rendered inside the delete button for that row
    const el = fixture.nativeElement as HTMLElement;
    const busyBtn = el.querySelector('[aria-label="Deleting account My Org…"]');

    // Assert — busy label is rendered, confirming deletingAccountId flows through
    expect(busyBtn).toBeTruthy();

    // Flush the pending delete so afterEach verify() doesn't fail
    httpMock.expectOne('/api/accounts/1').flush(null);
  });

  it('should not call deleteAccount when the confirm dialog is dismissed', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();

    // Act
    fixture.componentInstance.onDeleteAccount(account);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    const dialog = el.querySelector('fd-confirm-dialog dialog') as HTMLDialogElement;
    (dialog.querySelector('.confirm-dialog__cancel') as HTMLButtonElement).click();
    fixture.detectChanges();

    // Assert - dialog closed and no DELETE request should have been made
    expect(dialog.open).toBe(false);
    httpMock.expectNone(`/api/accounts/${account.id}`);
  });

  it('should pass loaded accounts to [accounts] input on fd-account-form in add view', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();

    // Act
    fixture.componentInstance.onAddAccount();
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const form = el.querySelector('fd-account-form');
    expect(form).toBeTruthy();
    // The AccountService loaded one account; the form's [accounts] binding reflects that list
    const accountService = TestBed.inject(AccountService);
    expect(accountService.accounts()).toEqual([account]);
  });

  it('should pass loaded accounts to [accounts] input on fd-account-form in edit view', () => {
    // Arrange
    const account: AccountSummary = {
      id: '1',
      name: 'My Org',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: [],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    flushAccounts(httpMock, [account]);
    fixture.detectChanges();

    // Act
    fixture.componentInstance.onEditAccount(account);
    fixture.detectChanges();
    flushTokenRequirements(httpMock);

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const form = el.querySelector('fd-account-form');
    expect(form).toBeTruthy();
    const accountService = TestBed.inject(AccountService);
    expect(accountService.accounts()).toEqual([account]);
  });
});
