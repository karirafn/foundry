import { TestBed } from '@angular/core/testing';
import { TimeoutError } from 'rxjs';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { AccountService } from './account.service';
import { AccountSummary, AffectedRepository, CreateAccountConflictResponse, CreateAccountRequest, CredentialCreationResult, CredentialUpdateResult, NamespaceConflict, TokenRequirements, UpdateAccountConflictResponse, UpdateAccountRequest } from './account.model';
import { ToastService } from '../../../core/services/toast.service';
import { AccountPresenceService } from '../../../core/services/account-presence.service';

const MOCK_ACCOUNT: AccountSummary = {
  id: '00000000-0000-0000-0000-000000000001',
  name: 'My GitHub',
  providerType: 'github',
  baseUrl: 'https://api.github.com/',
  hasToken: true,
  tokenStatus: 'present',
  deniedRepositories: [],
  tokenInvalidSince: null,
  nonConformingToken: null,
  namespaces: [],
  tokenExpiry: { status: 'notChecked', expiresAt: null },
};

const MOCK_ACCOUNT_2: AccountSummary = {
  id: '00000000-0000-0000-0000-000000000002',
  name: 'Work GitHub',
  providerType: 'github',
  baseUrl: 'https://api.github.com/',
  hasToken: true,
  tokenStatus: 'present',
  deniedRepositories: [],
  tokenInvalidSince: null,
  nonConformingToken: null,
  namespaces: [],
  tokenExpiry: { status: 'notChecked', expiresAt: null },
};

const REFUSED_BODY = {
  type: 'tag:foundry,2026:problems/Repository.RemovalBlocked',
  title: 'Conflict',
  status: 409,
  detail: 'The repositories cannot be removed while a worker is still active on: acme/api#42 (in_progress), acme/web#7 (triage_in_progress).',
  blockingIssues: [
    { repositorySlug: 'acme/api', issueNumber: 42, state: 'in_progress' },
    { repositorySlug: 'acme/web', issueNumber: 7, state: 'triage_in_progress' },
  ],
};

function makeUpdateResult(account: AccountSummary, affected: AffectedRepository[] = []): CredentialUpdateResult {
  return { credential: account, affectedRepositories: affected };
}

function setupService() {
  TestBed.configureTestingModule({
    providers: [
      AccountService,
      AccountPresenceService,
      provideHttpClient(),
      provideHttpClientTesting(),
    ],
  });
  return {
    service: TestBed.inject(AccountService),
    httpMock: TestBed.inject(HttpTestingController),
    accountPresence: TestBed.inject(AccountPresenceService),
  };
}

describe('AccountService', () => {
  let service: AccountService;
  let httpMock: HttpTestingController;
  let accountPresence: AccountPresenceService;

  beforeEach(() => {
    const setup = setupService();
    service = setup.service;
    httpMock = setup.httpMock;
    accountPresence = setup.accountPresence;
  });

  afterEach(() => httpMock.verify());

  // Cycle 1: initial signal state
  it('should start with empty accounts, loading false, and no errors', () => {
    // Arrange / Act — no calls yet

    // Assert
    expect(service.accounts()).toEqual([]);
    expect(service.loading()).toBe(false);
    expect(service.saving()).toBe(false);
    expect(service.deletingAccountId()).toBeNull();
    expect(service.validating()).toBe(false);
    expect(service.saveSuccess()).toBe(false);
    expect(service.validationResult()).toBeNull();
    expect(service.saveError()).toBeNull();
    expect(service.deleteFailure()).toBeNull();
    expect(service.loadError()).toBeNull();
    expect(service.conflicts()).toEqual([]);
  });

  it('should report the accounts load as loaded, or failed when the request fails', async () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    const loaded = service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT]);
    const failed = service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush('boom', { status: 500, statusText: 'Server Error' });

    // Assert
    expect(await loaded).toBe('loaded');
    expect(await failed).toBe('failed');
    expect(consoleError).toHaveBeenCalledOnce();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/accounts' }));
  });

  // Cycle 2: loadAccounts populates accounts signal
  it('should populate accounts after loadAccounts succeeds', () => {
    // Arrange / Act
    service.loadAccounts();
    const req = httpMock.expectOne('/api/accounts');
    req.flush([MOCK_ACCOUNT]);

    // Assert
    expect(service.accounts()).toEqual([MOCK_ACCOUNT]);
    expect(service.loading()).toBe(false);
  });

  // Cycle 3: loadAccounts sets loading true during request
  it('should set loading to true while loadAccounts is in flight', () => {
    // Arrange / Act
    service.loadAccounts();

    // Assert — before flush
    expect(service.loading()).toBe(true);
    httpMock.expectOne('/api/accounts').flush([]);
  });

  it('should set loading to false after loadAccounts succeeds', () => {
    // Arrange
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT]);

    // Assert
    expect(service.loading()).toBe(false);
  });

  it('should set loading to false when loadAccounts fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });

    // Assert
    expect(service.loading()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/accounts' }));
  });

  it('should set loadError when loadAccounts fails with a ProblemDetails body', () => {
    // Arrange
    service.loadAccounts();
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush(
      { type: 'tag:foundry,2026:problems/Account.NotFound', title: 'Forbidden', status: 403, detail: 'Forbidden' },
      { status: 403, statusText: 'Forbidden' }
    );

    // Assert
    expect(service.loadError()).toBe('Forbidden');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 403, url: '/api/accounts' }));
  });

  it('should clear loadError at start of loadAccounts', () => {
    // Arrange — first call that fails
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });

    // Act — second call clears error immediately
    service.loadAccounts();

    // Assert — error is cleared before response
    expect(service.loadError()).toBeNull();
    httpMock.expectOne('/api/accounts').flush([]);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/accounts' }));
  });

  // Cycle 4: loadAccounts loads multiple accounts
  it('should populate multiple accounts', () => {
    // Arrange / Act
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT, MOCK_ACCOUNT_2]);

    // Assert
    expect(service.accounts().length).toBe(2);
    expect(service.accounts()[0].name).toBe('My GitHub');
    expect(service.accounts()[1].name).toBe('Work GitHub');
  });

  function makeCreationResult(account: AccountSummary, affected: AffectedRepository[] = []): CredentialCreationResult {
    return { credential: account, affectedRepositories: affected };
  }

  // Cycle 5: createAccount calls POST /api/accounts
  it('should POST to /api/accounts when createAccount is called', () => {
    // Arrange
    const request: CreateAccountRequest = {
      providerType: 'github',
      baseUrl: 'https://api.github.com',
      token: 'ghp_test',
    };

    // Act
    service.createAccount(request);
    const req = httpMock.expectOne('/api/accounts');

    // Assert
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual(request);
    req.flush(makeCreationResult(MOCK_ACCOUNT), { status: 201, statusText: 'Created' });
  });

  it('should set saving to true while createAccount is in flight', () => {
    // Arrange
    const request: CreateAccountRequest = {
      providerType: 'github',
      baseUrl: 'https://api.github.com',
      token: 'ghp_test',
    };

    // Act
    service.createAccount(request);

    // Assert — before flush
    expect(service.saving()).toBe(true);
    httpMock.expectOne('/api/accounts').flush(makeCreationResult(MOCK_ACCOUNT), { status: 201, statusText: 'Created' });
  });

  it('should set saving to false and saveSuccess to true after createAccount succeeds', () => {
    // Arrange
    const request: CreateAccountRequest = {
      providerType: 'github',
      baseUrl: 'https://api.github.com',
      token: 'ghp_test',
    };
    service.createAccount(request);
    httpMock.expectOne('/api/accounts').flush(makeCreationResult(MOCK_ACCOUNT), { status: 201, statusText: 'Created' });

    // Assert
    expect(service.saving()).toBe(false);
    expect(service.saveSuccess()).toBe(true);
  });

  it('should add the new account to accounts signal after createAccount succeeds', () => {
    // Arrange
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([]);

    const request: CreateAccountRequest = {
      providerType: 'github',
      baseUrl: 'https://api.github.com',
      token: 'ghp_test',
    };

    // Act
    service.createAccount(request);
    httpMock.expectOne('/api/accounts').flush(makeCreationResult(MOCK_ACCOUNT), { status: 201, statusText: 'Created' });

    // Assert
    expect(service.accounts()).toContain(MOCK_ACCOUNT);
  });

  it('should set saving to false when createAccount fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    const request: CreateAccountRequest = {
      providerType: 'github',
      baseUrl: 'https://api.github.com',
      token: 'ghp_test',
    };
    service.createAccount(request);
    httpMock.expectOne('/api/accounts').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.saving()).toBe(false);
    expect(service.saveSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/accounts' }));
  });

  it('should set saveError when createAccount fails with a ProblemDetails body', () => {
    // Arrange
    const request: CreateAccountRequest = {
      providerType: 'github',
      baseUrl: 'https://api.github.com',
      token: 'ghp_test',
    };
    service.createAccount(request);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush(
      { type: 'tag:foundry,2026:problems/Account.DuplicateName', title: 'Bad Request', status: 400, detail: 'An account with this name already exists.' },
      { status: 400, statusText: 'Bad Request' }
    );

    // Assert
    expect(service.saveError()).toBe('An account with this name already exists.');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/accounts' }));
  });

  it('should clear saveError at start of createAccount', () => {
    // Arrange — first call that fails
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'x' });
    httpMock.expectOne('/api/accounts').flush('Bad Request', { status: 400, statusText: 'Bad Request' });

    // Act — second call clears error immediately
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'y' });

    // Assert — error is cleared before response
    expect(service.saveError()).toBeNull();
    httpMock.expectOne('/api/accounts').flush(makeCreationResult(MOCK_ACCOUNT), { status: 201, statusText: 'Created' });
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/accounts' }));
  });

  // Conflict (409) handling
  it('should set conflicts signal when createAccount returns 409 with reason NamespaceConflict', () => {
    // Arrange
    const conflicts: NamespaceConflict[] = [
      { namespace: 'myorg', holderCredentialId: 'cred-1', holderName: 'Old Account' },
    ];
    const body: CreateAccountConflictResponse = {
      reason: 'NamespaceConflict',
      message: 'One or more derived namespaces are already claimed by other accounts.',
      conflicts,
    };
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush(body, { status: 409, statusText: 'Conflict' });

    // Assert
    expect(service.conflicts()).toEqual(conflicts);
    expect(service.saveError()).toBeNull();
    expect(service.saving()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: '/api/accounts' }));
  });

  it('should clear conflicts at start of createAccount', () => {
    // Arrange — first call returns conflicts
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const conflicts: NamespaceConflict[] = [
      { namespace: 'myorg', holderCredentialId: 'cred-1', holderName: 'Old Account' },
    ];
    const conflictBody: CreateAccountConflictResponse = {
      reason: 'NamespaceConflict',
      message: 'One or more derived namespaces are already claimed by other accounts.',
      conflicts,
    };
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_x' });
    httpMock.expectOne('/api/accounts').flush(conflictBody, { status: 409, statusText: 'Conflict' });
    expect(service.conflicts().length).toBe(1);

    // Act — second call should clear conflicts immediately
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_y' });

    // Assert — conflicts cleared before response
    expect(service.conflicts()).toEqual([]);
    httpMock.expectOne('/api/accounts').flush(makeCreationResult(MOCK_ACCOUNT), { status: 201, statusText: 'Created' });
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: '/api/accounts' }));
  });

  it('should set saveError for 422 TakeoverValidationResponse listing invalid namespaces', () => {
    // Arrange
    const body = { invalidNamespaces: ['ns-a', 'ns-b'] };
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush(body, { status: 422, statusText: 'Unprocessable Entity' });

    // Assert
    expect(service.saveError()).toBe('Invalid namespaces for takeover: ns-a, ns-b.');
    expect(service.conflicts()).toEqual([]);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 422, url: '/api/accounts' }));
  });

  it('should set affectedRepositories when createAccount succeeds with affected repos', () => {
    // Arrange
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/repo', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });

    // Act
    httpMock.expectOne('/api/accounts').flush(makeCreationResult(MOCK_ACCOUNT, affected), { status: 201, statusText: 'Created' });

    // Assert
    expect(service.affectedRepositories()).toEqual(affected);
  });

  it('should include takeoverNamespaces in POST body when provided', () => {
    // Arrange
    const request: CreateAccountRequest = {
      providerType: 'github',
      baseUrl: 'https://api.github.com',
      token: 'ghp_test',
      takeoverNamespaces: ['myorg'],
    };

    // Act
    service.createAccount(request);
    const req = httpMock.expectOne('/api/accounts');

    // Assert
    expect(req.request.body.takeoverNamespaces).toEqual(['myorg']);
    req.flush(makeCreationResult(MOCK_ACCOUNT), { status: 201, statusText: 'Created' });
  });

  it('should set saveError when updateAccount fails with a ProblemDetails body', () => {
    // Arrange
    const id = MOCK_ACCOUNT.id;
    const request: UpdateAccountRequest = {
      baseUrl: 'https://api.github.com',
      token: null,
    };
    service.updateAccount(id, request);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${id}`).flush(
      { type: 'tag:foundry,2026:problems/Account.DuplicateName', title: 'Conflict', status: 409, detail: 'An account with this name already exists.' },
      { status: 409, statusText: 'Conflict' }
    );

    // Assert
    expect(service.saveError()).toBe('An account with this name already exists.');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should clear saveError at start of updateAccount', () => {
    // Arrange — updateAccount call that fails
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush('Conflict', {
      status: 409,
      statusText: 'Conflict',
    });

    // Act — second updateAccount call clears error immediately
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });

    // Assert — error is cleared before response
    expect(service.saveError()).toBeNull();
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT));
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  // Claimed-elsewhere (409 with UpdateAccountConflictResponse, reason ClaimedElsewhere) — update path
  it('should set saveError naming holders when updateAccount returns 409 with reason ClaimedElsewhere', () => {
    // Arrange — server now composes the message
    const body: UpdateAccountConflictResponse = {
      reason: 'ClaimedElsewhere',
      message: 'Cannot rotate token: all derived namespaces are claimed by other accounts — myorg (held by Other Account).',
    };
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: 'ghp_new' });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(body, {
      status: 409,
      statusText: 'Conflict',
    });

    // Assert — saveError names the holder (rendered from server-composed message)
    expect(service.saveError()).toContain('Other Account');
    expect(service.saveSuccess()).toBe(false);
    expect(service.saving()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should not populate conflicts() when updateAccount returns 409 with reason ClaimedElsewhere', () => {
    // Arrange — conflicts starts empty (fresh service)
    expect(service.conflicts()).toEqual([]);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act — update-path 409 with claimed-elsewhere body
    const body: UpdateAccountConflictResponse = {
      reason: 'ClaimedElsewhere',
      message: 'Cannot rotate token: all derived namespaces are claimed by other accounts — myorg (held by Other Account).',
    };
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: 'ghp_new' });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(body, {
      status: 409,
      statusText: 'Conflict',
    });

    // Assert — conflicts() remains empty (takeover panel must NOT activate on the update path)
    expect(service.conflicts()).toEqual([]);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should set saveError rendering server-composed message naming all holders when multiple namespaces are claimed elsewhere', () => {
    // Arrange — server composes the message listing all holders; client renders it without assembly
    const body: UpdateAccountConflictResponse = {
      reason: 'ClaimedElsewhere',
      message: 'Cannot rotate token: all derived namespaces are claimed by other accounts — org-a (held by Account Alpha), org-b (held by Account Beta).',
    };
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: 'ghp_new' });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(body, {
      status: 409,
      statusText: 'Conflict',
    });

    // Assert — both holder names appear in saveError (client renders server message, does not assemble it)
    const error = service.saveError();
    expect(error).toContain('Account Alpha');
    expect(error).toContain('Account Beta');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should set saveError from message when createAccount returns 409 with unrecognised reason (AC5)', () => {
    // Arrange — an unexpected reason value the client has not seen before
    const body = {
      reason: 'SomethingNew',
      message: 'A new conflict type occurred.',
      conflicts: [],
    };
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush(body, { status: 409, statusText: 'Conflict' });

    // Assert — message surfaces, conflicts remain empty
    expect(service.saveError()).toBe('A new conflict type occurred.');
    expect(service.conflicts()).toEqual([]);
    expect(service.saving()).toBe(false);
    expect(service.saveSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: '/api/accounts' }));
  });

  it('should set saveError from message when createAccount returns 409 with reason DuplicateAccount (AC6)', () => {
    // Arrange — duplicate-account reason carries a message and empty conflicts; no takeover offered
    const body: CreateAccountConflictResponse = {
      reason: 'DuplicateAccount',
      message: 'An account with this name already exists.',
      conflicts: [],
    };
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush(body, { status: 409, statusText: 'Conflict' });

    // Assert — saveError set from message; conflicts empty (no takeover panel)
    expect(service.saveError()).toBe('An account with this name already exists.');
    expect(service.conflicts()).toEqual([]);
    expect(service.saving()).toBe(false);
    expect(service.saveSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: '/api/accounts' }));
  });

  it('should set saveError from extracted message and not throw when createAccount returns 409 with null body', () => {
    // Arrange — a null/empty body that cannot be cast to CreateAccountConflictResponse
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush(null, { status: 409, statusText: 'Conflict' });

    // Assert — falls through to extracted message; does not throw; conflicts stay empty
    expect(service.saveError()).not.toBeNull();
    expect(service.conflicts()).toEqual([]);
    expect(service.saving()).toBe(false);
    expect(service.saveSuccess()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: '/api/accounts' }));
  });

  // Cycle 6: updateAccount calls PUT /api/accounts/{id}
  it('should PUT to /api/accounts/{id} when updateAccount is called', () => {
    // Arrange
    const id = '00000000-0000-0000-0000-000000000001';
    const request: UpdateAccountRequest = {
      baseUrl: 'https://api.github.com',
      token: 'ghp_updated',
    };

    // Act
    service.updateAccount(id, request);
    const req = httpMock.expectOne(`/api/accounts/${id}`);

    // Assert
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual(request);
    req.flush(makeUpdateResult({ ...MOCK_ACCOUNT, name: 'Updated GitHub' }));
  });

  it('should set saving to true while updateAccount is in flight', () => {
    // Arrange
    const id = MOCK_ACCOUNT.id;
    const request: UpdateAccountRequest = {
      baseUrl: 'https://api.github.com',
      token: null,
    };

    // Act
    service.updateAccount(id, request);

    // Assert — before flush
    expect(service.saving()).toBe(true);
    httpMock.expectOne(`/api/accounts/${id}`).flush(makeUpdateResult(MOCK_ACCOUNT));
  });

  it('should set saving to false and saveSuccess to true after updateAccount succeeds', () => {
    // Arrange
    const id = MOCK_ACCOUNT.id;
    const request: UpdateAccountRequest = {
      baseUrl: 'https://api.github.com',
      token: null,
    };
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT]);

    // Act
    service.updateAccount(id, request);
    httpMock.expectOne(`/api/accounts/${id}`).flush(makeUpdateResult({ ...MOCK_ACCOUNT, name: 'Updated' }));

    // Assert
    expect(service.saving()).toBe(false);
    expect(service.saveSuccess()).toBe(true);
  });

  it('should replace the updated account in accounts signal after updateAccount succeeds', () => {
    // Arrange
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT, MOCK_ACCOUNT_2]);

    const updatedAccount: AccountSummary = { ...MOCK_ACCOUNT, name: 'Updated GitHub' };
    const request: UpdateAccountRequest = {
      baseUrl: 'https://api.github.com',
      token: null,
    };

    // Act
    service.updateAccount(MOCK_ACCOUNT.id, request);
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(updatedAccount));

    // Assert
    const accounts = service.accounts();
    expect(accounts.length).toBe(2);
    expect(accounts.find(a => a.id === MOCK_ACCOUNT.id)?.name).toBe('Updated GitHub');
    expect(accounts.find(a => a.id === MOCK_ACCOUNT_2.id)?.name).toBe('Work GitHub');
  });

  // Cycle 7: deleteAccount calls DELETE /api/accounts/{id}
  it('should DELETE /api/accounts/{id} when deleteAccount is called', () => {
    // Arrange
    const id = MOCK_ACCOUNT.id;

    // Act
    service.deleteAccount(id);
    const req = httpMock.expectOne(`/api/accounts/${id}`);

    // Assert
    expect(req.request.method).toBe('DELETE');
    req.flush(null, { status: 204, statusText: 'No Content' });
  });

  it('should set deletingAccountId to the account id while deleteAccount is in flight', () => {
    // Arrange
    const id = MOCK_ACCOUNT.id;

    // Act
    service.deleteAccount(id);

    // Assert — before flush
    expect(service.deletingAccountId()).toBe(id);
    httpMock.expectOne(`/api/accounts/${id}`).flush(null, { status: 204, statusText: 'No Content' });
  });

  it('should set deletingAccountId to null after deleteAccount succeeds', () => {
    // Arrange
    service.deleteAccount(MOCK_ACCOUNT.id);
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(null, {
      status: 204,
      statusText: 'No Content',
    });

    // Assert
    expect(service.deletingAccountId()).toBeNull();
  });

  it('should set a failed deleteFailure when deleteAccount fails with a ProblemDetails body', () => {
    // Arrange
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT]);
    service.deleteAccount(MOCK_ACCOUNT.id);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(
      { type: 'tag:foundry,2026:problems/Account.InUse', title: 'Conflict', status: 409, detail: 'Account is in use.' },
      { status: 409, statusText: 'Conflict' }
    );

    // Assert
    expect(service.deleteFailure()).toEqual({ kind: 'failed', message: 'Account is in use.' });
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should set a refused deleteFailure when deleteAccount is refused with blocking issues', () => {
    // Arrange
    service.deleteAccount(MOCK_ACCOUNT.id);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(REFUSED_BODY, { status: 409, statusText: 'Conflict' });

    // Assert
    expect(service.deleteFailure()).toEqual({
      kind: 'refused',
      blockingIssues: [
        { repositorySlug: 'acme/api', issueNumber: 42, state: 'in_progress' },
        { repositorySlug: 'acme/web', issueNumber: 7, state: 'triage_in_progress' },
      ],
    });
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should clear the screen-reader announcement when deleteAccount is refused', () => {
    // Arrange
    service.deleteAccount(MOCK_ACCOUNT.id);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(REFUSED_BODY, { status: 409, statusText: 'Conflict' });

    // Assert — the page's alert region is the only announcer of a refusal.
    expect(service.srAnnouncement()).toBe('');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should keep the account in the list when deleteAccount is refused', () => {
    // Arrange
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT]);
    service.deleteAccount(MOCK_ACCOUNT.id);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(REFUSED_BODY, { status: 409, statusText: 'Conflict' });

    // Assert
    expect(service.accounts().map(a => a.id)).toEqual([MOCK_ACCOUNT.id]);
    expect(service.deletingAccountId()).toBeNull();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should clear deleteFailure at start of deleteAccount', () => {
    // Arrange — first call that fails
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.deleteAccount(MOCK_ACCOUNT.id);
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush('Conflict', {
      status: 409,
      statusText: 'Conflict',
    });

    // Act — second call clears error immediately
    service.deleteAccount(MOCK_ACCOUNT.id);

    // Assert — error is cleared before response
    expect(service.deleteFailure()).toBeNull();
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(null, {
      status: 204,
      statusText: 'No Content',
    });
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  it('should remove the deleted account from accounts signal after deleteAccount succeeds', () => {
    // Arrange
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT, MOCK_ACCOUNT_2]);

    // Act
    service.deleteAccount(MOCK_ACCOUNT.id);
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(null, {
      status: 204,
      statusText: 'No Content',
    });

    // Assert
    const accounts = service.accounts();
    expect(accounts.length).toBe(1);
    expect(accounts[0].id).toBe(MOCK_ACCOUNT_2.id);
  });

  // Cycle 7b: affectedRepositories signal
  it('should start with affectedRepositories as null', () => {
    // Arrange / Act — no calls yet

    // Assert
    expect(service.affectedRepositories()).toBeNull();
  });

  it('should set affectedRepositories signal after updateAccount succeeds with affected repos', () => {
    // Arrange
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/repo', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];

    // Act
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, affected));

    // Assert
    expect(service.affectedRepositories()).toEqual(affected);
  });

  it('should set affectedRepositories to empty array when no repos are affected', () => {
    // Arrange / Act
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, []));

    // Assert
    expect(service.affectedRepositories()).toEqual([]);
  });

  it('should show confirmation toast when updateAccount succeeds with no affected repos', () => {
    // Arrange
    const toastService = TestBed.inject(ToastService);
    const showSpy = vi.spyOn(toastService, 'show');

    // Act
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, []));

    // Assert
    expect(showSpy).toHaveBeenCalledWith('Token updated. All repositories retained their access.');
  });

  it('should not show toast when updateAccount succeeds with affected repos', () => {
    // Arrange
    const toastService = TestBed.inject(ToastService);
    const showSpy = vi.spyOn(toastService, 'show');
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/repo', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];

    // Act
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, affected));

    // Assert
    expect(showSpy).not.toHaveBeenCalled();
  });

  it('should reset affectedRepositories to null at start of updateAccount', () => {
    // Arrange — first call that sets affected repos
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/repo', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, affected));

    // Act — second call resets signal before response
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });

    // Assert — signal reset immediately
    expect(service.affectedRepositories()).toBeNull();
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT));
  });

  it('should reset affectedRepositories to null at start of createAccount', () => {
    // Arrange — first set affected repos via updateAccount
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/repo', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, affected));

    // Act — createAccount resets signal before response
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_new' });

    // Assert — signal reset immediately
    expect(service.affectedRepositories()).toBeNull();
    httpMock.expectOne('/api/accounts').flush(makeCreationResult(MOCK_ACCOUNT_2), { status: 201, statusText: 'Created' });
  });

  it('should clear affectedRepositories when clearAffectedRepositories is called', () => {
    // Arrange — set affected repos
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/repo', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, affected));

    // Act
    service.clearAffectedRepositories();

    // Assert
    expect(service.affectedRepositories()).toBeNull();
  });

  // Cycle 8: validateToken calls POST /api/accounts/validate-token
  it('should POST to /api/accounts/validate-token when validateToken is called', () => {
    // Arrange
    const request = { token: 'ghp_test', baseUrl: 'https://api.github.com', providerType: 'GitHub' };

    // Act
    service.validateToken(request);
    const req = httpMock.expectOne('/api/accounts/validate-token');

    // Assert
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual(request);
    req.flush({ isValid: true, isAuthFailure: false, scopesVerified: true, missingScopes: [], accountName: null });
  });

  it('should set validating to true while validateToken is in flight', () => {
    // Arrange
    const request = { token: 'ghp_test', baseUrl: 'https://api.github.com', providerType: 'GitHub' };

    // Act
    service.validateToken(request);

    // Assert — before flush
    expect(service.validating()).toBe(true);
    httpMock.expectOne('/api/accounts/validate-token').flush({
      isValid: true,
      isAuthFailure: false,
      scopesVerified: true,
      missingScopes: [],
      accountName: null,
    });
  });

  it('should set validationResult after validateToken succeeds', () => {
    // Arrange
    const request = { token: 'ghp_test', baseUrl: 'https://api.github.com', providerType: 'GitHub' };
    service.validateToken(request);
    httpMock.expectOne('/api/accounts/validate-token').flush({
      isValid: true,
      isAuthFailure: false,
      scopesVerified: true,
      missingScopes: [],
      accountName: null,
    });

    // Assert
    expect(service.validating()).toBe(false);
    expect(service.validationResult()).toEqual({
      isValid: true,
      isAuthFailure: false,
      scopesVerified: true,
      missingScopes: [],
      accountName: null,
    });
  });

  it('should set validating to false when validateToken fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    const request = { token: 'bad', baseUrl: 'https://api.github.com', providerType: 'GitHub' };
    service.validateToken(request);
    httpMock.expectOne('/api/accounts/validate-token').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.validating()).toBe(false);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/accounts/validate-token' }));
  });

  it('should set validationError when validateToken fails', () => {
    // Arrange
    const request = { token: 'bad', baseUrl: 'https://api.github.com', providerType: 'GitHub' };
    service.validateToken(request);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts/validate-token').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Assert
    expect(service.validationError()).not.toBeNull();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/accounts/validate-token' }));
  });

  it('should clear validationError at start of validateToken', () => {
    // Arrange — first call that fails
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.validateToken({ token: 'bad', baseUrl: 'https://api.github.com', providerType: 'GitHub' });
    httpMock.expectOne('/api/accounts/validate-token').flush('Bad Request', {
      status: 400,
      statusText: 'Bad Request',
    });

    // Act — second call clears error immediately
    service.validateToken({ token: 'good', baseUrl: 'https://api.github.com', providerType: 'GitHub' });

    // Assert — error is cleared before response
    expect(service.validationError()).toBeNull();
    httpMock.expectOne('/api/accounts/validate-token').flush({
      isValid: true,
      isAuthFailure: false,
      scopesVerified: true,
      missingScopes: [],
      accountName: null,
    });
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 400, url: '/api/accounts/validate-token' }));
  });

  // Cycle 9: getTokenRequirements fetches from correct lowercased URL
  it('should GET /api/providers/github/token-requirements for GitHub provider', async () => {
    // Arrange
    const mockRequirements: TokenRequirements = {
      providerType: 'github',
      tokenTypeLabel: 'GitHub fine-grained personal access token',
      permissions: [{ label: 'Contents (read and write)', verification: 'probe' }, { label: 'Workflows (read and write)', verification: 'unverifiable' }],
      creationUrlTemplate: '{baseUrl}/settings/personal-access-tokens/new?name=Foundry&contents=write&issues=write&pull_requests=write&workflows=write',
      resourceOwnerHint: 'Fine-grained tokens are bound to a single resource owner. To reach an organization\'s repositories, choose that organization as the token\'s resource owner when creating the token.',
      closingNote: null,
      creationNote: null,
    };

    // Act
    const promise = service.getTokenRequirements('GitHub');
    const req = httpMock.expectOne('/api/providers/github/token-requirements');

    // Assert request
    expect(req.request.method).toBe('GET');
    req.flush(mockRequirements);

    const result = await promise;
    expect(result).toEqual(mockRequirements);
  });

  // Cycle 10: getTokenRequirements uses correct URL for GitLab
  it('should GET /api/providers/gitlab/token-requirements for GitLab provider', async () => {
    // Arrange
    const mockRequirements: TokenRequirements = {
      providerType: 'gitlab',
      tokenTypeLabel: 'GitLab personal access token',
      permissions: [{ label: 'api', verification: 'scope' }],
      creationUrlTemplate: '{baseUrl}/-/user_settings/personal_access_tokens',
      resourceOwnerHint: null,
      closingNote: null,
      creationNote: null,
    };

    // Act
    const promise = service.getTokenRequirements('GitLab');
    const req = httpMock.expectOne('/api/providers/gitlab/token-requirements');

    // Assert
    expect(req.request.method).toBe('GET');
    req.flush(mockRequirements);

    const result = await promise;
    expect(result).toEqual(mockRequirements);
  });

  // Cycle 11: second call for same provider serves cache, no new HTTP request
  it('should serve cached TokenRequirements on a second call for the same provider', async () => {
    // Arrange
    const mockRequirements: TokenRequirements = {
      providerType: 'github',
      tokenTypeLabel: 'GitHub fine-grained personal access token',
      permissions: [{ label: 'Contents (read and write)', verification: 'probe' }, { label: 'Workflows (read and write)', verification: 'unverifiable' }],
      creationUrlTemplate: '{baseUrl}/settings/personal-access-tokens/new?name=Foundry&contents=write&issues=write&pull_requests=write&workflows=write',
      resourceOwnerHint: 'Fine-grained tokens are bound to a single resource owner. To reach an organization\'s repositories, choose that organization as the token\'s resource owner when creating the token.',
      closingNote: null,
      creationNote: null,
    };

    // Act — first call fetches
    const firstPromise = service.getTokenRequirements('GitHub');
    httpMock.expectOne('/api/providers/github/token-requirements').flush(mockRequirements);
    const firstResult = await firstPromise;

    // Act — second call should resolve from cache
    const secondResult = await service.getTokenRequirements('GitHub');

    // Assert — no second HTTP request was made
    httpMock.expectNone('/api/providers/github/token-requirements');
    expect(secondResult).toEqual(mockRequirements);
    // Assert — same object reference proves the cache returned the stored instance
    expect(secondResult).toBe(firstResult);
  });

  // Presence effect — Cycle 1: loadAccounts with ≥1 account sets hasAccounts to true
  it('should set hasAccounts to true in AccountPresenceService after loadAccounts returns accounts', () => {
    // Arrange / Act
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT]);
    TestBed.flushEffects();

    // Assert
    expect(accountPresence.hasAccounts()).toBe(true);
  });

  // Presence effect — Cycle 2: loadAccounts with empty list sets hasAccounts to false
  it('should set hasAccounts to false in AccountPresenceService after loadAccounts returns empty list', () => {
    // Arrange — first load with an account to get to true
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT]);
    TestBed.flushEffects();

    // Act — reload with empty list
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([]);
    TestBed.flushEffects();

    // Assert
    expect(accountPresence.hasAccounts()).toBe(false);
  });

  // Presence effect — Cycle 3: createAccount adding an account flips hasAccounts to true
  it('should set hasAccounts to true in AccountPresenceService after createAccount adds an account', () => {
    // Arrange — start with empty state (hasAccounts false)
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([]);
    TestBed.flushEffects();
    expect(accountPresence.hasAccounts()).toBe(false);

    // Act
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
    httpMock.expectOne('/api/accounts').flush(
      { credential: MOCK_ACCOUNT, affectedRepositories: [] },
      { status: 201, statusText: 'Created' }
    );
    TestBed.flushEffects();

    // Assert
    expect(accountPresence.hasAccounts()).toBe(true);
  });

  // Presence effect — Cycle 4: deleting the last account flips hasAccounts to false
  it('should set hasAccounts to false in AccountPresenceService after the last account is deleted', () => {
    // Arrange — load one account so hasAccounts is true
    service.loadAccounts();
    httpMock.expectOne('/api/accounts').flush([MOCK_ACCOUNT]);
    TestBed.flushEffects();
    expect(accountPresence.hasAccounts()).toBe(true);

    // Act — delete the only account
    service.deleteAccount(MOCK_ACCOUNT.id);
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(null, { status: 204, statusText: 'No Content' });
    TestBed.flushEffects();

    // Assert
    expect(accountPresence.hasAccounts()).toBe(false);
  });

  // Announcements — createAccount start
  it('should set start announcement when createAccount is called', () => {
    // Arrange / Act
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });

    // Assert — announcement set before response
    expect(service.srAnnouncement()).toBe('Adding account. Contacting the provider — this may take a few seconds.');
    httpMock.expectOne('/api/accounts').flush(
      { credential: MOCK_ACCOUNT, affectedRepositories: [] },
      { status: 201, statusText: 'Created' }
    );
  });

  // Announcements — updateAccount start
  it('should set start announcement when updateAccount is called', () => {
    // Arrange / Act
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });

    // Assert — announcement set before response
    expect(service.srAnnouncement()).toBe('Updating account. Contacting the provider — this may take a few seconds.');
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT));
  });

  // Announcements — deleteAccount start
  it('should set start announcement when deleteAccount is called', () => {
    // Arrange / Act
    service.deleteAccount(MOCK_ACCOUNT.id);

    // Assert — announcement set before response
    expect(service.srAnnouncement()).toBe('Deleting account. Contacting the provider — this may take a few seconds.');
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(null, { status: 204, statusText: 'No Content' });
  });

  // Announcements — createAccount terminal success (no repos affected)
  it('should set terminal success announcement when createAccount succeeds with no affected repos', () => {
    // Arrange
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });

    // Act
    httpMock.expectOne('/api/accounts').flush(
      { credential: MOCK_ACCOUNT, affectedRepositories: [] },
      { status: 201, statusText: 'Created' }
    );

    // Assert
    expect(service.srAnnouncement()).toBe('Account added.');
  });

  // Announcements — createAccount terminal success (repos affected — richer message preserved)
  it('should set richer terminal announcement when createAccount succeeds with affected repos', () => {
    // Arrange
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/repo', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });

    // Act
    httpMock.expectOne('/api/accounts').flush(
      { credential: MOCK_ACCOUNT, affectedRepositories: affected },
      { status: 201, statusText: 'Created' }
    );

    // Assert — richer message preserved, not overridden by plain terminal
    expect(service.srAnnouncement()).toBe('Account added. 1 repositories affected — review below.');
  });

  // Announcements — updateAccount terminal success (no repos affected — toast shown, plain terminal set)
  it('should set terminal success announcement when updateAccount succeeds with no affected repos', () => {
    // Arrange
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, []));

    // Assert
    expect(service.srAnnouncement()).toBe('Account updated.');
  });

  // Announcements — updateAccount terminal success (repos affected — richer message preserved)
  it('should set richer terminal announcement when updateAccount succeeds with affected repos', () => {
    // Arrange
    const affected: AffectedRepository[] = [
      { id: 'repo-1', slug: 'org/repo', previousStatus: 'eligible', newStatus: 'ineligible' },
    ];
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(makeUpdateResult(MOCK_ACCOUNT, affected));

    // Assert — richer message preserved
    expect(service.srAnnouncement()).toBe('Token updated. 1 repositories affected — review below.');
  });

  // Announcements — deleteAccount terminal success
  it('should set terminal success announcement when deleteAccount succeeds', () => {
    // Arrange
    service.deleteAccount(MOCK_ACCOUNT.id);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(null, { status: 204, statusText: 'No Content' });

    // Assert
    expect(service.srAnnouncement()).toBe('Account deleted.');
  });

  // Announcements — createAccount terminal error
  it('should set terminal error announcement when createAccount fails', () => {
    // Arrange
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne('/api/accounts').flush(
      { type: 'tag:foundry,2026:problems/Account.Unauthorized', title: 'Unauthorized', status: 401, detail: 'Unauthorized.' },
      { status: 401, statusText: 'Unauthorized' }
    );

    // Assert
    expect(service.srAnnouncement()).toBe('Could not add account: Unauthorized.');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 401, url: '/api/accounts' }));
  });

  // Announcements — updateAccount terminal error
  it('should set terminal error announcement when updateAccount fails', () => {
    // Arrange
    service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(
      { type: 'tag:foundry,2026:problems/Account.InvalidToken', title: 'Unprocessable Entity', status: 422, detail: 'Token is invalid.' },
      { status: 422, statusText: 'Unprocessable Entity' }
    );

    // Assert
    expect(service.srAnnouncement()).toBe('Could not update account: Token is invalid.');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 422, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  // Announcements — deleteAccount terminal error
  it('should set terminal error announcement when deleteAccount fails', () => {
    // Arrange
    service.deleteAccount(MOCK_ACCOUNT.id);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

    // Act
    httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(
      { type: 'tag:foundry,2026:problems/Account.InUse', title: 'Conflict', status: 409, detail: 'Account is in use.' },
      { status: 409, statusText: 'Conflict' }
    );

    // Assert
    expect(service.srAnnouncement()).toBe('Could not delete account: Account is in use.');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${MOCK_ACCOUNT.id}` }));
  });

  // Announcements — alternation: two identical creates re-fire start announcement
  it('should re-fire start announcement on second identical createAccount call after terminal', () => {
    // Arrange — first create cycle
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
    const startAnnouncement = service.srAnnouncement();
    httpMock.expectOne('/api/accounts').flush(
      { credential: MOCK_ACCOUNT, affectedRepositories: [] },
      { status: 201, statusText: 'Created' }
    );
    const terminalAnnouncement = service.srAnnouncement();

    // Precondition — announcements differ
    expect(startAnnouncement).not.toBe(terminalAnnouncement);

    // Act — second identical create
    service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });

    // Assert — announcement changed back to start text
    expect(service.srAnnouncement()).toBe(startAnnouncement);
    httpMock.expectOne('/api/accounts').flush(
      { credential: MOCK_ACCOUNT_2, affectedRepositories: [] },
      { status: 201, statusText: 'Created' }
    );
  });

  // Timeout — createAccount times out after 60 seconds
  describe('mutation timeout', () => {
    beforeEach(() => {
      vi.useFakeTimers();
    });

    afterEach(() => {
      vi.useRealTimers();
    });

    it('should clear saving and set saveError when createAccount request times out after 60s', () => {
      // Arrange
      service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
      expect(service.saving()).toBe(true);
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      // Act — advance past timeout; the timeout operator cancels the underlying request
      vi.advanceTimersByTime(60_000);

      // Assert — state reflects timeout error, no response was flushed
      expect(service.saving()).toBe(false);
      expect(service.saveError()).toBe('The request timed out. Please try again.');
      expect(consoleError).toHaveBeenCalledWith(expect.any(TimeoutError));

      // Drain the cancelled request so httpMock.verify() passes
      httpMock.match('/api/accounts');
    });

    it('should set timeout terminal error announcement when createAccount times out', () => {
      // Arrange
      service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'ghp_test' });
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      // Act
      vi.advanceTimersByTime(60_000);

      // Assert
      expect(service.srAnnouncement()).toBe('Could not add account: The request timed out. Please try again.');
      expect(consoleError).toHaveBeenCalledWith(expect.any(TimeoutError));

      // Drain the cancelled request
      httpMock.match('/api/accounts');
    });

    it('should clear deletingAccountId and set a failed deleteFailure when deleteAccount request times out after 60s', () => {
      // Arrange
      service.deleteAccount(MOCK_ACCOUNT.id);
      expect(service.deletingAccountId()).toBe(MOCK_ACCOUNT.id);
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      // Act — advance past timeout
      vi.advanceTimersByTime(60_000);

      // Assert
      expect(service.deletingAccountId()).toBeNull();
      expect(service.deleteFailure()).toEqual({ kind: 'failed', message: 'The request timed out. Please try again.' });
      expect(consoleError).toHaveBeenCalledWith(expect.any(TimeoutError));

      // Drain the cancelled request
      httpMock.match(`/api/accounts/${MOCK_ACCOUNT.id}`);
    });

    it('should set timeout terminal error announcement when updateAccount times out', () => {
      // Arrange
      service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      // Act
      vi.advanceTimersByTime(60_000);

      // Assert
      expect(service.srAnnouncement()).toBe('Could not update account: The request timed out. Please try again.');
      expect(consoleError).toHaveBeenCalledWith(expect.any(TimeoutError));

      // Drain the cancelled request
      httpMock.match(`/api/accounts/${MOCK_ACCOUNT.id}`);
    });

    it('should set timeout terminal error announcement when deleteAccount times out', () => {
      // Arrange
      service.deleteAccount(MOCK_ACCOUNT.id);
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      // Act
      vi.advanceTimersByTime(60_000);

      // Assert
      expect(service.srAnnouncement()).toBe('Could not delete account: The request timed out. Please try again.');
      expect(consoleError).toHaveBeenCalledWith(expect.any(TimeoutError));

      // Drain the cancelled request
      httpMock.match(`/api/accounts/${MOCK_ACCOUNT.id}`);
    });

    it('should clear saving and set saveError when updateAccount request times out after 60s', () => {
      // Arrange
      service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
      expect(service.saving()).toBe(true);
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      // Act — advance past timeout
      vi.advanceTimersByTime(60_000);

      // Assert
      expect(service.saving()).toBe(false);
      expect(service.saveError()).toBe('The request timed out. Please try again.');
      expect(consoleError).toHaveBeenCalledWith(expect.any(TimeoutError));

      // Drain the cancelled request
      httpMock.match(`/api/accounts/${MOCK_ACCOUNT.id}`);
    });
  });

  // Cycle 12: different providers each fetch once independently
  it('should fetch each provider independently without cross-provider cache sharing', async () => {
    // Arrange
    const githubRequirements: TokenRequirements = {
      providerType: 'github',
      tokenTypeLabel: 'GitHub fine-grained personal access token',
      permissions: [{ label: 'Contents (read and write)', verification: 'probe' }, { label: 'Workflows (read and write)', verification: 'unverifiable' }],
      creationUrlTemplate: '{baseUrl}/settings/personal-access-tokens/new?name=Foundry&contents=write&issues=write&pull_requests=write&workflows=write',
      resourceOwnerHint: 'Fine-grained tokens are bound to a single resource owner. To reach an organization\'s repositories, choose that organization as the token\'s resource owner when creating the token.',
      closingNote: null,
      creationNote: null,
    };
    const gitlabRequirements: TokenRequirements = {
      providerType: 'gitlab',
      tokenTypeLabel: 'GitLab personal access token',
      permissions: [{ label: 'api', verification: 'scope' }],
      creationUrlTemplate: '{baseUrl}/-/user_settings/personal_access_tokens',
      resourceOwnerHint: null,
      closingNote: null,
      creationNote: null,
    };

    // Act — fetch GitHub
    const githubPromise = service.getTokenRequirements('GitHub');
    httpMock.expectOne('/api/providers/github/token-requirements').flush(githubRequirements);
    await githubPromise;

    // Act — fetch GitLab (must still make its own HTTP request)
    const gitlabPromise = service.getTokenRequirements('GitLab');
    httpMock.expectOne('/api/providers/gitlab/token-requirements').flush(gitlabRequirements);
    const gitlabResult = await gitlabPromise;

    // Assert — GitLab was fetched, not served from GitHub cache
    expect(gitlabResult).toEqual(gitlabRequirements);

    // Assert — subsequent calls are now cached for both
    await service.getTokenRequirements('GitHub');
    await service.getTokenRequirements('GitLab');
    httpMock.expectNone('/api/providers/github/token-requirements');
    httpMock.expectNone('/api/providers/gitlab/token-requirements');
  });

  describe('without a detail in the failure body', () => {
    const NO_BODY = { status: 500, statusText: 'Internal Server Error' };

    function expectReadable(text: string | null, expected: string): void {
      expect(text).toBe(expected);
      expect(text).not.toContain('Http failure');
      expect(text).not.toContain('/api/');
    }

    beforeEach(() => vi.spyOn(console, 'error').mockImplementation(() => undefined));

    it('should show a sentence when loading accounts fails', () => {
      service.loadAccounts();
      httpMock.expectOne('/api/accounts').flush(null, NO_BODY);

      expectReadable(service.loadError(), "Couldn't load accounts.");
    });

    it('should show the same sentence when the browser is offline', () => {
      service.loadAccounts();
      httpMock.expectOne('/api/accounts').error(new ProgressEvent('error'));

      expectReadable(service.loadError(), "Couldn't load accounts.");
    });

    it('should show a sentence and announce it alone when adding an account fails', () => {
      service.createAccount({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'x' });
      httpMock.expectOne('/api/accounts').flush(null, NO_BODY);

      expectReadable(service.saveError(), "Couldn't add the account. Try again.");
      expect(service.srAnnouncement()).toBe("Couldn't add the account. Try again.");
    });

    it('should show a sentence and announce it alone when updating an account fails', () => {
      service.updateAccount(MOCK_ACCOUNT.id, { baseUrl: 'https://api.github.com', token: null });
      httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(null, NO_BODY);

      expectReadable(service.saveError(), "Couldn't update the account. Try again.");
      expect(service.srAnnouncement()).toBe("Couldn't update the account. Try again.");
    });

    it('should show a sentence when checking the token fails', () => {
      service.validateToken({ providerType: 'github', baseUrl: 'https://api.github.com', token: 'x' });
      httpMock.expectOne('/api/accounts/validate-token').flush(null, NO_BODY);

      expectReadable(service.validationError(), "Couldn't check the token. Try again.");
    });

    it('should show a sentence and announce it alone when deleting an account fails', () => {
      service.deleteAccount(MOCK_ACCOUNT.id);
      httpMock.expectOne(`/api/accounts/${MOCK_ACCOUNT.id}`).flush(null, NO_BODY);

      expect(service.deleteFailure()).toEqual({ kind: 'failed', message: 'The request failed. Try again.' });
      expect(service.srAnnouncement()).toBe('The request failed. Try again.');
    });
  });
});
