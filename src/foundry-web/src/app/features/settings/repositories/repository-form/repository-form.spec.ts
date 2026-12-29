import { TestBed } from '@angular/core/testing';
import { RepositoryFormComponent } from './repository-form';
import { AccountSummary } from '../../accounts/account.model';
import {
  AvailableRepository,
  CreateRepositoryRequest,
  CreateRepositoryResponse,
  RepositorySummary,
  UpdateRepositoryRequest,
} from '../repository.model';

const GITHUB_EXPLANATION = "Your token lacks push permission or SSO isn't authorized.";
const GITLAB_EXPLANATION = "Your token's role is below Maintainer.";

const MOCK_ACCOUNT: AccountSummary = {
  id: '00000000-0000-0000-0000-000000000001',
  name: 'My GitHub',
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

const MOCK_ACCOUNT_2: AccountSummary = {
  id: '00000000-0000-0000-0000-000000000002',
  name: 'Work GitHub',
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

const MOCK_REPOSITORY: RepositorySummary = {
  id: '00000000-0000-0000-0000-000000000010',
  slug: 'my-org/my-repo',
  accountId: '00000000-0000-0000-0000-000000000001',
  accountName: 'My GitHub',
  providerType: 'github',
  position: 0,
  pollIntervalSeconds: 300,
  effectivePollIntervalSeconds: 300,
  pollIntervalIsDefault: false,
  isActive: true,
  maxConcurrentWorkers: 1,
  rebaseAfterRun: true,
  mergeWhenChecksPass: false,
  reviewPullRequests: true,
  personMergedPaths: [],
  branchRulesUnavailableOnPlan: false,
  lastPolledAt: '2026-06-15T10:00:00Z',
  eligibility: { status: 'eligible', violations: [], warnings: [], reason: null },
};

const MOCK_AVAILABLE: AvailableRepository[] = [
  { slug: 'my-org/my-repo', isPrivate: false, canPush: true, isMonitored: false },
  { slug: 'my-org/other-repo', isPrivate: true, canPush: true, isMonitored: false },
  { slug: 'my-org/third-repo', isPrivate: false, canPush: false, isMonitored: false },
];

const MOCK_AVAILABLE_MIXED: AvailableRepository[] = [
  { slug: 'my-org/writable-repo', isPrivate: false, canPush: true, isMonitored: false },
  { slug: 'my-org/readonly-repo', isPrivate: false, canPush: false, isMonitored: false },
];

const MOCK_AVAILABLE_ALL_READONLY: AvailableRepository[] = [
  { slug: 'my-org/readonly-a', isPrivate: false, canPush: false, isMonitored: false },
  { slug: 'my-org/readonly-b', isPrivate: false, canPush: false, isMonitored: false },
];

const MOCK_AVAILABLE_WITH_MONITORED: AvailableRepository[] = [
  { slug: 'my-org/monitored-repo', isPrivate: false, canPush: true, isMonitored: true },
  { slug: 'my-org/selectable-repo', isPrivate: false, canPush: true, isMonitored: false },
];

const MOCK_AVAILABLE_MONITORED_NO_PUSH: AvailableRepository[] = [
  { slug: 'my-org/monitored-nopush', isPrivate: false, canPush: false, isMonitored: true },
  { slug: 'my-org/selectable-repo', isPrivate: false, canPush: true, isMonitored: false },
];

function setup(overrides: {
  repository?: RepositorySummary | null;
  accounts?: AccountSummary[];
  availableRepositories?: AvailableRepository[];
  loadingAvailable?: boolean;
  loadAvailableError?: string | null;
  saving?: boolean;
  saveError?: string | null;
  hasClaims?: boolean;
  noPushAccessExplanation?: string;
  outcome?: CreateRepositoryResponse | null;
} = {}) {
  const fixture = TestBed.createComponent(RepositoryFormComponent);
  fixture.componentRef.setInput('repository', overrides.repository ?? null);
  fixture.componentRef.setInput('accounts', overrides.accounts ?? []);
  fixture.componentRef.setInput('availableRepositories', overrides.availableRepositories ?? []);
  fixture.componentRef.setInput('loadingAvailable', overrides.loadingAvailable ?? false);
  fixture.componentRef.setInput('loadAvailableError', overrides.loadAvailableError ?? null);
  fixture.componentRef.setInput('saving', overrides.saving ?? false);
  fixture.componentRef.setInput('saveError', overrides.saveError ?? null);
  fixture.componentRef.setInput('hasClaims', overrides.hasClaims ?? false);
  fixture.componentRef.setInput('noPushAccessExplanation', overrides.noPushAccessExplanation ?? '');
  fixture.componentRef.setInput('outcome', overrides.outcome ?? null);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, el: fixture.nativeElement as HTMLElement };
}

describe('RepositoryFormComponent', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [RepositoryFormComponent],
    }).compileComponents();
  });

  // Cycle 1: add mode renders heading "Add repository"
  it('should render "Add repository" heading in add mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: null });

    // Assert
    const heading = el.querySelector('.repository-form__heading');
    expect(heading?.textContent?.trim()).toBe('Add repository');
  });

  // Cycle 2: edit mode renders heading "Edit repository"
  it('should render "Edit repository" heading in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const heading = el.querySelector('.repository-form__heading');
    expect(heading?.textContent?.trim()).toBe('Edit repository');
  });

  // Cycle 3: cancel link renders and emits cancel
  it('should render a cancel link', () => {
    // Arrange

    // Act
    const { el } = setup();

    // Assert
    const cancelLink = el.querySelector('.repository-form__cancel-link');
    expect(cancelLink).toBeTruthy();
    expect(cancelLink?.textContent).toContain('Cancel');
  });

  it('should emit cancel when cancel link is clicked', () => {
    // Arrange
    const { el, component } = setup();
    let emitted = false;
    component.cancel.subscribe(() => { emitted = true; });

    // Act
    const cancelLink = el.querySelector('.repository-form__cancel-link') as HTMLElement;
    cancelLink.click();

    // Assert
    expect(emitted).toBe(true);
  });

  // Cycle 4: add mode shows account dropdown
  it('should render account dropdown in add mode', () => {
    // Arrange

    // Act
    const { el } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT, MOCK_ACCOUNT_2],
    });

    // Assert
    const label = el.querySelector('label[for="repository-account"]');
    expect(label).toBeTruthy();
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    expect(select).toBeTruthy();
  });

  it('should populate account dropdown options from accounts input', () => {
    // Arrange

    // Act
    const { el } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT, MOCK_ACCOUNT_2],
    });

    // Assert
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    const options = select.querySelectorAll('option:not([disabled])');
    expect(options.length).toBe(2);
    expect(options[0].textContent?.trim()).toBe('My GitHub (github.com)');
    expect(options[1].textContent?.trim()).toBe('Work GitHub (github.com)');
  });

  it('should not render account dropdown in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const select = el.querySelector('#repository-account');
    expect(select).toBeNull();
  });

  // Cycle 5: selecting account emits accountSelected
  it('should emit accountSelected when user picks an account', () => {
    // Arrange
    const { el, component, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT, MOCK_ACCOUNT_2],
    });
    let emitted: string | undefined;
    component.accountSelected.subscribe((id: string) => { emitted = id; });

    // Act
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert
    expect(emitted).toBe(MOCK_ACCOUNT.id);
  });

  // Cycle 6: repository picker appears after account is selected
  it('should not render repository picker before account is selected', () => {
    // Arrange

    // Act
    const { el } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
    });

    // Assert
    const combobox = el.querySelector('[role="combobox"]');
    expect(combobox).toBeNull();
  });

  it('should render repository picker after account is selected', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });

    // Act — select an account
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert
    const combobox = el.querySelector('[role="combobox"]');
    expect(combobox).toBeTruthy();
  });

  // Cycle 7: repository picker shows loading state
  it('should show loading state in picker when loadingAvailable is true', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      loadingAvailable: true,
    });

    // Act — select an account to show the picker
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert
    const loading = el.querySelector('.repository-form__picker-loading');
    expect(loading).toBeTruthy();
    expect(loading?.textContent).toContain('Loading repositories');
    const spinner = el.querySelector('fd-spinner');
    expect(spinner).toBeTruthy();
  });

  it('should not show fd-spinner when loadingAvailable is false', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
      loadingAvailable: false,
    });

    // Act — select an account to show the picker
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert
    const spinner = el.querySelector('fd-spinner');
    expect(spinner).toBeNull();
  });

  // Cycle 8: repository picker shows error state
  it('should show error state in picker when loadAvailableError is set', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      loadAvailableError: 'Failed to load repositories',
    });

    // Act — select an account
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert
    const error = el.querySelector('.repository-form__picker-error');
    expect(error).toBeTruthy();
    expect(error?.textContent).toContain('Failed to load repositories');
    const retryBtn = el.querySelector('.repository-form__picker-retry-btn');
    expect(retryBtn).toBeTruthy();
    expect(retryBtn?.textContent).toContain('Retry');
  });

  // Cycle 9: repository picker filters by search text
  it('should filter available repositories by substring match on slug', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });

    // Act — select account then open picker
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Type to filter
    combobox.value = 'other';
    combobox.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Assert
    const options = el.querySelectorAll('[role="option"]');
    expect(options.length).toBe(1);
    expect(options[0].textContent?.trim()).toContain('other-repo');
  });

  // Cycle 10: selecting a repository option sets the slug and closes dropdown
  it('should set slug and close dropdown when a repository option is selected', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });

    // Act — select account then open picker and click option
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    const option = el.querySelector('[role="option"]') as HTMLElement;
    option.click();
    fixture.detectChanges();

    // Assert
    expect(combobox.value).toBe('my-org/my-repo');
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox).toBeTruthy();
    expect(listbox.hidden).toBe(true);
  });

  // Cycle 11: no matching repos shows empty message
  it('should show empty state when no repositories match filter', () => {
    // Arrange — hasClaims: true so filter-empty message is shown (not the no-claims status)
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
      hasClaims: true,
    });

    // Act — select account then open picker and type non-matching text
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    combobox.value = 'zzz-no-match';
    combobox.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Assert
    const empty = el.querySelector('.repository-form__picker-empty');
    expect(empty).toBeTruthy();
    expect(empty?.textContent).toContain('No matching repositories');
  });

  // Cycle 12: poll interval field
  it('should render poll interval field with label and number input', () => {
    // Arrange

    // Act
    const { el } = setup();

    // Assert
    const label = el.querySelector('label[for="repository-poll-interval"]');
    expect(label).toBeTruthy();
    const input = el.querySelector('#repository-poll-interval') as HTMLInputElement;
    expect(input).toBeTruthy();
    expect(input.type).toBe('number');
    expect(input.min).toBe('1');
    expect(input.max).toBe('1440');
  });

  it('should default poll interval to 5 in add mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: null });

    // Assert
    const input = el.querySelector('#repository-poll-interval') as HTMLInputElement;
    expect(input.value).toBe('5');
  });

  // Cycle 13: edit mode shows read-only slug and account
  it('should show read-only repository slug in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const slug = el.querySelector('.repository-form__read-only-slug');
    expect(slug).toBeTruthy();
    expect(slug?.textContent?.trim()).toBe('my-org/my-repo');
  });

  it('should show read-only account name in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const account = el.querySelector('.repository-form__read-only-account');
    expect(account).toBeTruthy();
    expect(account?.textContent?.trim()).toBe('My GitHub');
  });

  // Cycle 14: edit mode pre-populates poll interval
  it('should pre-populate poll interval from repository in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert — MOCK_REPOSITORY has pollIntervalSeconds: 300 = 5 minutes
    const input = el.querySelector('#repository-poll-interval') as HTMLInputElement;
    expect(input.value).toBe('5');
  });

  it('should show empty poll interval when repository has null pollIntervalSeconds', () => {
    // Arrange

    // Act
    const { el } = setup({
      repository: { ...MOCK_REPOSITORY, pollIntervalSeconds: null },
    });

    // Assert
    const input = el.querySelector('#repository-poll-interval') as HTMLInputElement;
    expect(input.value).toBe('');
  });

  // Cycle 15: edit mode active toggle
  it('should render active toggle in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const toggle = el.querySelector('#repository-active') as HTMLInputElement;
    expect(toggle).toBeTruthy();
    expect(toggle.type).toBe('checkbox');
  });

  it('should pre-populate active toggle from repository in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert — MOCK_REPOSITORY.isActive = true
    const toggle = el.querySelector('#repository-active') as HTMLInputElement;
    expect(toggle.checked).toBe(true);
  });

  it('should not render active toggle in add mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: null });

    // Assert
    const toggle = el.querySelector('#repository-active');
    expect(toggle).toBeNull();
  });

  // Cycle 16: save error alert
  it('should show save error when saveError is set', () => {
    // Arrange

    // Act
    const { el } = setup({ saveError: 'Something went wrong' });

    // Assert
    const errorEl = el.querySelector('.repository-form__save-error');
    expect(errorEl).toBeTruthy();
    expect(errorEl?.getAttribute('role')).toBe('alert');
    expect(errorEl?.textContent).toContain('Something went wrong');
  });

  it('should not show save error content when saveError is null', () => {
    // Arrange

    // Act
    const { el } = setup({ saveError: null });

    // Assert — wrapper always present, content is empty
    const errorEl = el.querySelector('.repository-form__save-error');
    expect(errorEl?.textContent?.trim()).toBeFalsy();
  });

  // Cycle 17: save button disabled states
  it('should render the save button', () => {
    // Arrange

    // Act
    const { el } = setup();

    // Assert
    const btn = el.querySelector('.repository-form__save-btn');
    expect(btn).toBeTruthy();
    expect(btn?.textContent?.trim()).toBe('Save');
  });

  it('should disable save button in add mode when no account selected', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: null, accounts: [MOCK_ACCOUNT] });

    // Assert
    const btn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    expect(btn.disabled).toBe(true);
  });

  it('should disable save button in add mode when account selected but no repo', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });

    // Act — select account but don't pick a repo
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert
    const btn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    expect(btn.disabled).toBe(true);
  });

  it('should disable save button when saving is true', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY, saving: true });

    // Assert
    const btn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    expect(btn.disabled).toBe(true);
  });

  function saveButton(el: HTMLElement): HTMLButtonElement {
    return el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
  }

  function typeInto(fixture: { detectChanges(): void }, el: HTMLElement, selector: string, value: string): void {
    const input = el.querySelector(selector) as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  it('should disable save button in edit mode while nothing differs from the saved repository', () => {
    const { el } = setup({ repository: MOCK_REPOSITORY, saving: false });

    expect(saveButton(el).disabled).toBe(true);
  });

  it('should enable save button in edit mode once the poll interval differs', () => {
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });

    typeInto(fixture, el, '#repository-poll-interval', '10');

    expect(saveButton(el).disabled).toBe(false);
  });

  it('should disable save button again when an edit is undone', () => {
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });
    typeInto(fixture, el, '#repository-poll-interval', '10');

    typeInto(fixture, el, '#repository-poll-interval', '5');

    expect(saveButton(el).disabled).toBe(true);
  });

  it('should enable save button when the worker limit differs', () => {
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });

    typeInto(fixture, el, '#repository-max-workers', '3');

    expect(saveButton(el).disabled).toBe(false);
  });

  it('should keep save disabled when a null poll interval stays empty', () => {
    const { el } = setup({ repository: { ...MOCK_REPOSITORY, pollIntervalSeconds: null } });

    expect(saveButton(el).disabled).toBe(true);
  });

  it('should keep save disabled when the worker limit is emptied and the saved limit is the default', () => {
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });
    typeInto(fixture, el, '#repository-max-workers', '');

    expect(saveButton(el).disabled).toBe(true);
  });

  it('should enable save button when the worker limit is emptied and the saved limit is not the default', () => {
    const { el, fixture } = setup({ repository: { ...MOCK_REPOSITORY, maxConcurrentWorkers: 3 } });
    typeInto(fixture, el, '#repository-max-workers', '');

    expect(saveButton(el).disabled).toBe(false);
  });

  it.each([
    'repository-review-pull-requests',
    'repository-rebase-after-run',
    'repository-merge-when-checks-pass',
    'repository-active',
  ])('should enable save button when the #%s checkbox is toggled', id => {
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });

    (el.querySelector(`#${id}`) as HTMLInputElement).click();
    fixture.detectChanges();

    expect(saveButton(el).disabled).toBe(false);
  });

  it('should keep save enabled in edit mode after a failed save leaves the edits in place', () => {
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });
    typeInto(fixture, el, '#repository-poll-interval', '10');

    fixture.componentRef.setInput('saveError', 'Could not save');
    fixture.detectChanges();

    expect(saveButton(el).disabled).toBe(false);
  });

  // Cycle 18: save emits CreateRepositoryRequest in add mode
  it('should emit CreateRepositoryRequest on save in add mode', () => {
    // Arrange
    const { el, component, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    // Select account
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Open picker and pick a repo
    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();
    const option = el.querySelector('[role="option"]') as HTMLElement;
    option.click();
    fixture.detectChanges();

    // Act
    const saveBtn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    saveBtn.click();

    // Assert — maxConcurrentWorkers defaults to 1 (signal default, not null); applyBranchRules defaults to true
    expect(emitted).toEqual({
      slug: 'my-org/my-repo',
      pollIntervalSeconds: 300, // 5 min * 60 sec
      maxConcurrentWorkers: 1,
      applyBranchRules: true,
      rebaseAfterRun: true,
      reviewPullRequests: true,
      mergeWhenChecksPass: false,
      personMergedPaths: [],
    });
  });

  // Cycle 19: save emits UpdateRepositoryRequest in edit mode
  it('should emit UpdateRepositoryRequest on save in edit mode', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: MOCK_REPOSITORY });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    // Change poll interval
    const pollInput = el.querySelector('#repository-poll-interval') as HTMLInputElement;
    pollInput.value = '10';
    pollInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Act
    const saveBtn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    saveBtn.click();

    // Assert
    expect(emitted).toEqual({
      pollIntervalSeconds: 600, // 10 min * 60 sec
      isActive: true,
      maxConcurrentWorkers: 1,
      rebaseAfterRun: true,
      reviewPullRequests: true,
      mergeWhenChecksPass: false,
      personMergedPaths: [],
    });
  });

  it('should include isActive in UpdateRepositoryRequest based on toggle state', () => {
    // Arrange
    const { el, component, fixture } = setup({
      repository: { ...MOCK_REPOSITORY, isActive: true },
    });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    // Toggle active off
    const toggle = el.querySelector('#repository-active') as HTMLInputElement;
    toggle.checked = false;
    toggle.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    const saveBtn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    saveBtn.click();

    // Assert
    expect((emitted as UpdateRepositoryRequest).isActive).toBe(false);
  });

  // Rebase after run toggle (#684)
  it('should seed the Rebase after run toggle from the repository in edit mode', () => {
    // Arrange / Act
    const { el } = setup({ repository: { ...MOCK_REPOSITORY, rebaseAfterRun: false } });

    // Assert
    const toggle = el.querySelector('#repository-rebase-after-run') as HTMLInputElement;
    expect(toggle).toBeTruthy();
    expect(toggle.checked).toBe(false);
    expect(el.querySelector('label[for="repository-rebase-after-run"]')?.textContent).toContain('Rebase after run');
  });

  it('should explain under the Rebase after run toggle every time Foundry rebases', () => {
    // Arrange / Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    expect(el.querySelector('#repository-rebase-after-run-hint')?.textContent).toContain(
      'Foundry rebases its pull requests onto the default branch after each run, before marking them ready, '
        + 'and before catching up a refused merge.',
    );
  });

  it('should send rebaseAfterRun false in UpdateRepositoryRequest when the toggle is turned off', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: { ...MOCK_REPOSITORY, rebaseAfterRun: true } });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    const toggle = el.querySelector('#repository-rebase-after-run') as HTMLInputElement;
    toggle.checked = false;
    toggle.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    (el.querySelector('.repository-form__save-btn') as HTMLButtonElement).click();

    // Assert
    expect((emitted as UpdateRepositoryRequest).rebaseAfterRun).toBe(false);
  });

  it('should send rebaseAfterRun true in UpdateRepositoryRequest when the toggle is turned on', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: { ...MOCK_REPOSITORY, rebaseAfterRun: false } });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    const toggle = el.querySelector('#repository-rebase-after-run') as HTMLInputElement;
    toggle.checked = true;
    toggle.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    (el.querySelector('.repository-form__save-btn') as HTMLButtonElement).click();

    // Assert
    expect((emitted as UpdateRepositoryRequest).rebaseAfterRun).toBe(true);
  });

  // Review pull requests toggle (ADR 0113)
  it('should seed the Review pull requests toggle from the repository in edit mode', () => {
    // Arrange / Act
    const { el } = setup({ repository: { ...MOCK_REPOSITORY, reviewPullRequests: false } });

    // Assert
    const toggle = el.querySelector('#repository-review-pull-requests') as HTMLInputElement;
    expect(toggle.checked).toBe(false);
    expect(toggle.getAttribute('aria-describedby')).toBe('repository-review-pull-requests-hint');
    expect(el.querySelector('label[for="repository-review-pull-requests"]')?.textContent).toContain('Review pull requests');
    expect(el.querySelector('#repository-review-pull-requests-hint')?.textContent?.trim()).toBe(
      "When every check passes, the review role reviews the pull request before Foundry merges it or hands it to you. If the review can't finish, the issue waits in your review.",
    );
  });

  it('should show the Review pull requests toggle checked when adding a repository', () => {
    // Arrange / Act
    const { el } = setup({ repository: null, accounts: [MOCK_ACCOUNT], availableRepositories: MOCK_AVAILABLE });

    // Assert
    const toggle = el.querySelector('#repository-review-pull-requests') as HTMLInputElement;
    expect(toggle).toBeTruthy();
    expect(toggle.checked).toBe(true);
  });

  it('should place the Review pull requests toggle above Merge when checks pass', () => {
    // Arrange / Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const review = el.querySelector('#repository-review-pull-requests') as HTMLInputElement;
    const merge = el.querySelector('#repository-merge-when-checks-pass') as HTMLInputElement;
    expect(review.compareDocumentPosition(merge) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('should send reviewPullRequests false in UpdateRepositoryRequest when the toggle is turned off', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: { ...MOCK_REPOSITORY, reviewPullRequests: true } });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    const toggle = el.querySelector('#repository-review-pull-requests') as HTMLInputElement;
    toggle.checked = false;
    toggle.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    (el.querySelector('.repository-form__save-btn') as HTMLButtonElement).click();

    // Assert
    expect((emitted as UpdateRepositoryRequest).reviewPullRequests).toBe(false);
  });

  // Merge when checks pass toggle (ADR 0105)
  it('should seed the Merge when checks pass toggle from the repository in edit mode', () => {
    // Arrange / Act
    const { el } = setup({ repository: { ...MOCK_REPOSITORY, mergeWhenChecksPass: true } });

    // Assert
    const toggle = el.querySelector('#repository-merge-when-checks-pass') as HTMLInputElement;
    expect(toggle.checked).toBe(true);
    expect(toggle.getAttribute('aria-describedby')).toBe('repository-merge-when-checks-pass-hint');
    expect(el.querySelector('label[for="repository-merge-when-checks-pass"]')?.textContent).toContain('Merge when checks pass');
    expect(el.querySelector('#repository-merge-when-checks-pass-hint')?.textContent).toContain(
      "This is Foundry's own merge, not the provider's auto-merge.",
    );
  });

  it('should show the Merge when checks pass toggle unchecked when adding a repository', () => {
    // Arrange / Act
    const { el } = setup({ repository: null, accounts: [MOCK_ACCOUNT], availableRepositories: MOCK_AVAILABLE });

    // Assert
    const toggle = el.querySelector('#repository-merge-when-checks-pass') as HTMLInputElement;
    expect(toggle).toBeTruthy();
    expect(toggle.checked).toBe(false);
  });

  it('should send mergeWhenChecksPass true in UpdateRepositoryRequest when the toggle is turned on', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: { ...MOCK_REPOSITORY, mergeWhenChecksPass: false } });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    const toggle = el.querySelector('#repository-merge-when-checks-pass') as HTMLInputElement;
    toggle.checked = true;
    toggle.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    (el.querySelector('.repository-form__save-btn') as HTMLButtonElement).click();

    // Assert
    expect((emitted as UpdateRepositoryRequest).mergeWhenChecksPass).toBe(true);
  });

  // Paths only you merge (ADR 0105)
  const PERSON_MERGED_PATHS_HINT =
    'Foundry leaves a pull request that changes one of these to you, even when every check passes. One path per line, from the repository root. End a directory with /.';

  function typePaths(el: HTMLElement, fixture: { detectChanges(): void }, text: string): void {
    const field = el.querySelector('#repository-person-merged-paths') as HTMLTextAreaElement;
    field.value = text;
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  it('should show the Paths only you merge field with its hint when editing a repository', () => {
    // Arrange / Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const field = el.querySelector('#repository-person-merged-paths') as HTMLTextAreaElement;
    expect(field.tagName).toBe('TEXTAREA');
    expect(field.getAttribute('aria-describedby')).toBe('repository-person-merged-paths-hint');
    expect(el.querySelector('label[for="repository-person-merged-paths"]')?.textContent?.trim()).toBe('Paths only you merge');
    expect(el.querySelector('#repository-person-merged-paths-hint')?.textContent?.trim()).toBe(PERSON_MERGED_PATHS_HINT);
  });

  it('should show an empty Paths only you merge field when adding a repository', () => {
    // Arrange / Act
    const { el } = setup({ repository: null, accounts: [MOCK_ACCOUNT], availableRepositories: MOCK_AVAILABLE });

    // Assert
    const field = el.querySelector('#repository-person-merged-paths') as HTMLTextAreaElement;
    expect(field).toBeTruthy();
    expect(field.value).toBe('');
  });

  it('should place the Paths only you merge field below Merge when checks pass', () => {
    // Arrange / Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const merge = el.querySelector('#repository-merge-when-checks-pass') as HTMLInputElement;
    const paths = el.querySelector('#repository-person-merged-paths') as HTMLTextAreaElement;
    expect(merge.compareDocumentPosition(paths) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('should seed the Paths only you merge field one path per line in edit mode', () => {
    // Arrange / Act
    const { el } = setup({ repository: { ...MOCK_REPOSITORY, personMergedPaths: ['workers/roles/', 'LICENSE'] } });

    // Assert
    expect((el.querySelector('#repository-person-merged-paths') as HTMLTextAreaElement).value).toBe('workers/roles/\nLICENSE');
  });

  it('should send the entered paths in UpdateRepositoryRequest, one per non-blank line', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: MOCK_REPOSITORY });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });
    typePaths(el, fixture, ' workers/roles/ \n\nLICENSE\n');

    // Act
    (el.querySelector('.repository-form__save-btn') as HTMLButtonElement).click();

    // Assert
    expect((emitted as UpdateRepositoryRequest).personMergedPaths).toEqual(['workers/roles/', 'LICENSE']);
  });

  it('should send an empty list in UpdateRepositoryRequest when every path is removed', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: { ...MOCK_REPOSITORY, personMergedPaths: ['LICENSE'] } });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });
    typePaths(el, fixture, '');

    // Act
    (el.querySelector('.repository-form__save-btn') as HTMLButtonElement).click();

    // Assert
    expect((emitted as UpdateRepositoryRequest).personMergedPaths).toEqual([]);
  });

  it('should keep Save disabled when the edited paths equal the saved list', () => {
    // Arrange
    const { el, fixture } = setup({ repository: { ...MOCK_REPOSITORY, personMergedPaths: ['LICENSE'] } });

    // Act
    typePaths(el, fixture, 'LICENSE\n');

    // Assert
    expect((el.querySelector('.repository-form__save-btn') as HTMLButtonElement).disabled).toBe(true);
  });

  it('should send the entered paths in CreateRepositoryRequest', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: null, accounts: [MOCK_ACCOUNT], availableRepositories: MOCK_AVAILABLE });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });
    component.onAccountChange(MOCK_ACCOUNT.id);
    component.selectRepo(MOCK_AVAILABLE[0]);
    fixture.detectChanges();
    typePaths(el, fixture, 'workers/entrypoint.sh');

    // Act
    (el.querySelector('.repository-form__save-btn') as HTMLButtonElement).click();

    // Assert
    expect((emitted as CreateRepositoryRequest).personMergedPaths).toEqual(['workers/entrypoint.sh']);
  });

  it('should keep the entered paths when the server refuses the list', () => {
    // Arrange
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });
    typePaths(el, fixture, '/LICENSE');

    // Act
    fixture.componentRef.setInput('saveError', "The path '/LICENSE' starts with '/'.");
    fixture.detectChanges();

    // Assert
    expect(el.querySelector('.repository-form__save-error')?.textContent).toContain("The path '/LICENSE' starts with '/'.");
    expect((el.querySelector('#repository-person-merged-paths') as HTMLTextAreaElement).value).toBe('/LICENSE');
  });

  // Cycle 20: keyboard navigation — ArrowDown opens dropdown
  it('should open dropdown on ArrowDown key in combobox', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });

    // Select account
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert dropdown not open initially
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox).toBeTruthy();
    expect(listbox.hidden).toBe(true);

    // Act — press ArrowDown
    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();

    // Assert
    expect(listbox.hidden).toBe(false);
  });

  // Cycle 21: keyboard navigation — Escape closes dropdown
  it('should close dropdown on Escape key', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });

    // Select account and open dropdown
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox.hidden).toBe(false);

    // Act — press Escape
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();

    // Assert
    expect(listbox.hidden).toBe(true);
  });

  // Cycle 22: keyboard navigation — Enter selects highlighted option
  it('should select first option on Enter key when dropdown is open', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });

    // Select account and open dropdown
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    // Open with ArrowDown (also moves to first option)
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();

    // Act — press Enter to select
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    fixture.detectChanges();

    // Assert
    expect(combobox.value).toBe('my-org/my-repo');
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox.hidden).toBe(true);
  });

  // Cycle 23: disable save when poll interval is invalid
  it('should disable save button when poll interval is out of valid range in edit mode', () => {
    // Arrange
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });

    // Act — set invalid interval (0)
    const pollInput = el.querySelector('#repository-poll-interval') as HTMLInputElement;
    pollInput.value = '0';
    pollInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Assert
    const btn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    expect(btn.disabled).toBe(true);
  });

  // Cycle 24: null pollIntervalSeconds emits correctly
  it('should emit null pollIntervalSeconds when poll interval input is empty in add mode', () => {
    // Arrange
    const { el, component, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    // Select account and pick repo
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();
    const option = el.querySelector('[role="option"]') as HTMLElement;
    option.click();
    fixture.detectChanges();

    // Clear poll interval
    const pollInput = el.querySelector('#repository-poll-interval') as HTMLInputElement;
    pollInput.value = '';
    pollInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Act
    const saveBtn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    saveBtn.click();

    // Assert
    expect((emitted as CreateRepositoryRequest).pollIntervalSeconds).toBeNull();
  });

  // Cycle 25: writable option is selectable
  it('should select a writable repository when clicked', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MIXED,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act — click the writable option (index 0)
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    options[0].click();
    fixture.detectChanges();

    // Assert
    expect(combobox.value).toBe('my-org/writable-repo');
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox.hidden).toBe(true);
  });

  // Cycle 26: non-writable option is not selectable and shows aria-disabled + reason
  it('should not select a non-writable repository when clicked', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MIXED,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act — click the non-writable option (index 1)
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    options[1].click();
    fixture.detectChanges();

    // Assert — slug unchanged, picker stays open
    expect(combobox.value).toBe('');
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox.hidden).toBe(false);
  });

  it('should render aria-disabled="true" on a non-writable option', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MIXED,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    expect(options[0].getAttribute('aria-disabled')).toBeNull();
    expect(options[1].getAttribute('aria-disabled')).toBe('true');
  });

  it('should render no per-row reason span on a non-writable option (reason is now in group note)', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MIXED,
      noPushAccessExplanation: GITHUB_EXPLANATION,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert — per-row reason span is gone; reason is now in the group note
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    const reasonEl = options[1].querySelector('.repository-form__picker-option-reason');
    expect(reasonEl).toBeNull();
    // Group note shows the explanation once
    const groupNote = el.querySelector('.repository-form__picker-group-note');
    expect(groupNote?.textContent?.trim()).toBe(GITHUB_EXPLANATION);
  });

  // Cycle 27: keyboard ArrowDown skips non-selectable options
  it('should skip disabled option and stay on writable when ArrowDown has no next selectable', () => {
    // Arrange — list: [writable@0, readonly@1]; second ArrowDown finds no next selectable
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MIXED,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    // First ArrowDown — lands on writable@0
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();
    expect(combobox.getAttribute('aria-activedescendant')).toBe('repo-option-0');

    // Second ArrowDown — no next selectable; active stays at writable@0
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();

    const activeOption = el.querySelector('[role="option"].repository-form__picker-option--active') as HTMLElement;
    expect(activeOption).toBeTruthy();
    expect(activeOption.getAttribute('aria-disabled')).toBeNull();
    expect(combobox.getAttribute('aria-activedescendant')).toBe('repo-option-0');
  });

  it('should skip a monitored row when navigating down with ArrowDown', () => {
    // Arrange — list: [monitored@0, selectable@1]; ArrowDown skips monitored to land on selectable
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_WITH_MONITORED,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    // First ArrowDown — skips monitored@0, lands on selectable@1
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();

    // Assert — active is the selectable option (index 1), not the monitored one (index 0)
    expect(combobox.getAttribute('aria-activedescendant')).toBe('repo-option-1');
    const activeOption = el.querySelector('[role="option"].repository-form__picker-option--active') as HTMLElement;
    expect(activeOption).toBeTruthy();
    expect(activeOption.getAttribute('aria-disabled')).toBeNull();
  });

  it('should land on writable option at index 0 when navigating with ArrowDown (writable sorted first)', () => {
    // Arrange — input list: [readonly, writable]; _sortedRepositories puts writable first
    const repos: AvailableRepository[] = [
      { slug: 'my-org/readonly-repo', isPrivate: false, canPush: false, isMonitored: false },
      { slug: 'my-org/writable-repo', isPrivate: false, canPush: true, isMonitored: false },
    ];
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: repos,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    // First ArrowDown — sorted: [writable@0, readonly@1]; lands on writable@0
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();

    expect(combobox.getAttribute('aria-activedescendant')).toBe('repo-option-0');
    const activeOption = el.querySelector('[role="option"].repository-form__picker-option--active') as HTMLElement;
    expect(activeOption).toBeTruthy();
    expect(activeOption.getAttribute('aria-disabled')).toBeNull();
  });

  it('should select writable option when Enter is pressed on a writable active option', () => {
    // Arrange — sorted: [writable@0, readonly@1]; ArrowDown lands on writable@0, Enter selects it
    const repos: AvailableRepository[] = [
      { slug: 'my-org/readonly-repo', isPrivate: false, canPush: false, isMonitored: false },
      { slug: 'my-org/writable-repo', isPrivate: false, canPush: true, isMonitored: false },
    ];
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: repos,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    // ArrowDown: sorted puts writable@0 first; lands on writable@0
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();
    expect(combobox.getAttribute('aria-activedescendant')).toBe('repo-option-0');

    // Enter should select the writable option
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    fixture.detectChanges();

    expect(combobox.value).toBe('my-org/writable-repo');
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox.hidden).toBe(true);
  });

  // Cycle 28: Enter key selects active option when selectable; no-op when no active
  it('should be a no-op when Enter is pressed with no active option', () => {
    // Arrange — no ArrowDown pressed; active index is -1
    const repos: AvailableRepository[] = [
      { slug: 'my-org/writable-repo', isPrivate: false, canPush: true, isMonitored: false },
    ];
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: repos,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Enter with no active option — should be a no-op
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    fixture.detectChanges();

    expect(combobox.value).toBe('');
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox.hidden).toBe(false);
  });

  // Cycle 29: all non-writable — arrows find no selectable option, active stays at -1
  it('should render all entries (not empty state) when all repos are non-writable', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_ALL_READONLY,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert — all entries shown, no filter-empty state
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    expect(options.length).toBe(2);
    const emptyState = el.querySelector('.repository-form__picker-empty');
    expect(emptyState).toBeNull();
  });

  it('should not move active descendant when ArrowDown is pressed on an all-disabled list', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_ALL_READONLY,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();

    // No selectable option — activeOptionIndex stays -1, no active class on any option
    const activeOption = el.querySelector('[role="option"].repository-form__picker-option--active');
    expect(activeOption).toBeNull();
    expect(combobox.getAttribute('aria-activedescendant')).toBeNull();
  });

  it('should not select any option when Enter is pressed with no active option on all-disabled list', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_ALL_READONLY,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    fixture.detectChanges();
    combobox.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    fixture.detectChanges();

    // Combobox value unchanged, listbox stays open (active index is -1, Enter no-ops)
    expect(combobox.value).toBe('');
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox.hidden).toBe(false);
  });

  // Cycle 30: add-mode options disambiguate accounts sharing name and host by namespaces
  it('should render distinct option text for accounts with the same name and host but disjoint namespaces', () => {
    // Arrange — two accounts with the same name and baseUrl but different namespaces
    const accountA: AccountSummary = {
      id: '00000000-0000-0000-0000-000000000003',
      name: 'Shared Name',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: ['team-alpha'],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };
    const accountB: AccountSummary = {
      id: '00000000-0000-0000-0000-000000000004',
      name: 'Shared Name',
      providerType: 'GitHub',
      baseUrl: 'https://github.com',
      hasToken: true,
      tokenStatus: 'present',
      deniedRepositories: [],
      tokenInvalidSince: null,
      nonConformingToken: null,
      namespaces: ['team-beta'],
      tokenExpiry: { status: 'notChecked', expiresAt: null },
    };

    // Act
    const { el } = setup({ repository: null, accounts: [accountA, accountB] });

    // Assert — option text includes namespaces, making them distinct
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    const options = select.querySelectorAll('option:not([disabled])');
    expect(options.length).toBe(2);
    const textA = options[0].textContent?.trim();
    const textB = options[1].textContent?.trim();
    expect(textA).toBe('Shared Name — team-alpha (github.com)');
    expect(textB).toBe('Shared Name — team-beta (github.com)');
  });

  // Cycle 31: edit mode still shows plain accountName (not the util output)
  it('should show plain accountName in read-only account field in edit mode', () => {
    // Arrange
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Act
    const accountField = el.querySelector('.repository-form__read-only-account');

    // Assert — plain name from RepositorySummary.accountName, not the util label
    expect(accountField?.textContent?.trim()).toBe('My GitHub');
  });

  // Cycle 32: monitored row — gutter check rendered, sr-only "already monitored" text, non-selectable
  it('should render the gutter check mark for a monitored repository option', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_WITH_MONITORED,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;

    // Assert — first option is monitored, has a gutter check element
    const gutter = options[0].querySelector('.repository-form__picker-option-gutter');
    expect(gutter).toBeTruthy();
    const check = options[0].querySelector('.repository-form__picker-check');
    expect(check).toBeTruthy();
    // Second option (selectable) has gutter but no check
    const gutterSelectable = options[1].querySelector('.repository-form__picker-option-gutter');
    expect(gutterSelectable).toBeTruthy();
    const checkSelectable = options[1].querySelector('.repository-form__picker-check');
    expect(checkSelectable).toBeNull();
  });

  it('should render sr-only "already monitored" text on a monitored repository option without a leading comma', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_WITH_MONITORED,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;

    // Assert — first (monitored) has sr-only "already monitored" with no leading comma
    const srText = options[0].querySelector('.sr-only');
    expect(srText?.textContent?.trim()).toBe('already monitored');
    // Second (selectable) has no such text
    const srTextSelectable = options[1].querySelector('.sr-only');
    expect(srTextSelectable).toBeNull();
  });

  it('should not select a monitored repository when clicked', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_WITH_MONITORED,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act — click the monitored option (index 0)
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    options[0].click();
    fixture.detectChanges();

    // Assert — slug unchanged, picker stays open
    expect(combobox.value).toBe('');
    const listbox = el.querySelector('[role="listbox"]') as HTMLElement;
    expect(listbox.hidden).toBe(false);
  });

  it('should render aria-disabled="true" on a monitored repository option', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_WITH_MONITORED,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    expect(options[0].getAttribute('aria-disabled')).toBe('true');
    expect(options[1].getAttribute('aria-disabled')).toBeNull();
  });

  // Cycle 33: monitored wins precedence — !canPush && isMonitored shows check, no per-row reason
  it('should show monitored check and no per-row reason for !canPush && isMonitored repo (sorted to unpushable group)', () => {
    // Arrange — MOCK_AVAILABLE_MONITORED_NO_PUSH: [monitored-nopush(canPush=false), selectable(canPush=true)]
    // After sorting: [selectable@0, monitored-nopush@1] (pushable first)
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MONITORED_NO_PUSH,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;

    // Assert — second option (index 1) is monitored+noPush (unpushable group, sorted after selectable)
    const check = options[1].querySelector('.repository-form__picker-check');
    expect(check).toBeTruthy();
    const reason = options[1].querySelector('.repository-form__picker-option-reason');
    expect(reason).toBeNull();
    const srMonitored = options[1].querySelector('.sr-only');
    expect(srMonitored?.textContent).toContain('already monitored');
  });

  // Cycle 34: gutter alignment — both monitored and non-monitored rows render a gutter cell
  it('should render gutter cells on both monitored and selectable option rows', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_WITH_MONITORED,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;

    // Assert — all rows have the gutter element for alignment
    options.forEach(option => {
      const gutter = option.querySelector('.repository-form__picker-option-gutter');
      expect(gutter).toBeTruthy();
      expect(gutter?.getAttribute('aria-hidden')).toBe('true');
    });
  });

  // Cycle 35: no-claims empty state — always-in-tree live region, never hidden/display:none
  it('should show "no claimed namespaces" message when picker is open and hasClaims is false', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: [],
      hasClaims: false,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act — open picker
    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert — persistent role="status" sibling, never hidden, text contains message
    const emptyStatus = el.querySelector('.repository-form__picker-empty-status');
    expect(emptyStatus).toBeTruthy();
    expect(emptyStatus?.getAttribute('role')).toBe('status');
    // Must NOT use hidden attribute (would remove from a11y tree)
    expect(emptyStatus?.hasAttribute('hidden')).toBe(false);
    expect(emptyStatus?.textContent).toContain('no claimed namespaces');
    // Verify it is NOT inside the listbox
    const listbox = el.querySelector('[role="listbox"]');
    expect(listbox?.contains(emptyStatus)).toBe(false);
  });

  it('should have empty text content in the status region when picker is closed', () => {
    // Arrange — picker closed (after account selection, before click)
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: [],
      hasClaims: false,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act — do NOT open picker

    // Assert — status element always in DOM, but text is empty so it does not announce
    const emptyStatus = el.querySelector('.repository-form__picker-empty-status');
    expect(emptyStatus).toBeTruthy();
    expect(emptyStatus?.hasAttribute('hidden')).toBe(false);
    expect(emptyStatus?.textContent?.trim()).toBe('');
  });

  // Cycle 36: has-claims-but-empty state — persistent live-region, never hidden
  it('should show "no repositories under claimed namespaces" when hasClaims is true but list is empty', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: [],
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act — open picker
    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert — persistent role="status", never hidden, text contains message, not inside listbox
    const emptyStatus = el.querySelector('.repository-form__picker-empty-status');
    expect(emptyStatus).toBeTruthy();
    expect(emptyStatus?.getAttribute('role')).toBe('status');
    expect(emptyStatus?.hasAttribute('hidden')).toBe(false);
    expect(emptyStatus?.textContent).toContain('No repositories under this account');
    const listbox = el.querySelector('[role="listbox"]');
    expect(listbox?.contains(emptyStatus)).toBe(false);
  });

  // Cycle 37: read-only row shows group note above it, not per-row reason
  it('should show explanation in group note (not per-row) for a read-only (canPush=false, isMonitored=false) option', () => {
    // Arrange
    const repos: AvailableRepository[] = [
      { slug: 'my-org/readonly-repo', isPrivate: false, canPush: false, isMonitored: false },
    ];
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: repos,
      hasClaims: true,
      noPushAccessExplanation: GITHUB_EXPLANATION,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;

    // Assert — per-row reason span is gone; group note has the explanation instead
    const reason = options[0].querySelector('.repository-form__picker-option-reason');
    expect(reason).toBeNull();
    const check = options[0].querySelector('.repository-form__picker-check');
    expect(check).toBeNull();
    // The sr-only for "already monitored" must not be present
    const srTexts = Array.from(options[0].querySelectorAll('.sr-only'));
    const hasMonitoredSr = srTexts.some(el => el.textContent?.includes('already monitored'));
    expect(hasMonitoredSr).toBe(false);
    // Group note shows explanation
    const groupNote = el.querySelector('.repository-form__picker-group-note');
    expect(groupNote?.textContent?.trim()).toBe(GITHUB_EXPLANATION);
  });

  // Cycle 39: max concurrent workers field renders with label and number input
  it('should render max concurrent workers field with label and number input', () => {
    // Arrange

    // Act
    const { el } = setup();

    // Assert
    const label = el.querySelector('label[for="repository-max-workers"]');
    expect(label).toBeTruthy();
    expect(label?.textContent?.trim()).toBe('Max concurrent workers');
    const input = el.querySelector('#repository-max-workers') as HTMLInputElement;
    expect(input).toBeTruthy();
    expect(input.type).toBe('number');
    expect(input.min).toBe('1');
    expect(input.max).toBe('20');
    expect(input.step).toBe('1');
  });

  it('should default max concurrent workers to 1 in add mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: null });

    // Assert
    const input = el.querySelector('#repository-max-workers') as HTMLInputElement;
    expect(input.value).toBe('1');
  });

  it('should render hint with aria-describedby on max concurrent workers input', () => {
    // Arrange

    // Act
    const { el } = setup();

    // Assert
    const input = el.querySelector('#repository-max-workers') as HTMLInputElement;
    expect(input.getAttribute('aria-describedby')).toBe('repository-max-workers-hint');
    const hint = el.querySelector('#repository-max-workers-hint');
    expect(hint).toBeTruthy();
    expect(hint?.textContent?.trim()).toBe(
      'How many workers may run at once for this repository (1–20). Default 1 — one worker at a time.'
    );
  });

  it('should pre-populate max concurrent workers from repository in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: { ...MOCK_REPOSITORY, maxConcurrentWorkers: 3 } });

    // Assert
    const input = el.querySelector('#repository-max-workers') as HTMLInputElement;
    expect(input.value).toBe('3');
  });

  it('should update max concurrent workers signal on input', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: MOCK_REPOSITORY });

    // Act
    const input = el.querySelector('#repository-max-workers') as HTMLInputElement;
    input.value = '5';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Assert — the input reflects the new value
    expect(input.value).toBe('5');
    expect((component as unknown as { _maxConcurrentWorkers: { (): number | '' } })._maxConcurrentWorkers()).toBe(5);
  });

  it('should disable save when max concurrent workers is below minimum (0)', () => {
    // Arrange
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });

    // Act
    const input = el.querySelector('#repository-max-workers') as HTMLInputElement;
    input.value = '0';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Assert
    const btn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    expect(btn.disabled).toBe(true);
  });

  it('should disable save when max concurrent workers exceeds maximum (21)', () => {
    // Arrange
    const { el, fixture } = setup({ repository: MOCK_REPOSITORY });

    // Act
    const input = el.querySelector('#repository-max-workers') as HTMLInputElement;
    input.value = '21';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Assert
    const btn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    expect(btn.disabled).toBe(true);
  });

  it('should show max concurrent workers field in add mode (not edit-mode-only)', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: null });

    // Assert
    const input = el.querySelector('#repository-max-workers');
    expect(input).toBeTruthy();
  });

  it('should emit maxConcurrentWorkers from signal in UpdateRepositoryRequest', () => {
    // Arrange
    const { el, component, fixture } = setup({ repository: MOCK_REPOSITORY });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    // Act — change workers to 4
    const input = el.querySelector('#repository-max-workers') as HTMLInputElement;
    input.value = '4';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    const saveBtn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    saveBtn.click();

    // Assert
    expect((emitted as UpdateRepositoryRequest).maxConcurrentWorkers).toBe(4);
  });

  it('should emit maxConcurrentWorkers from signal (not null) in CreateRepositoryRequest', () => {
    // Arrange
    const { el, component, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    // Select account and pick repo
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();
    const option = el.querySelector('[role="option"]') as HTMLElement;
    option.click();
    fixture.detectChanges();

    // Change workers to 3
    const workersInput = el.querySelector('#repository-max-workers') as HTMLInputElement;
    workersInput.value = '3';
    workersInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Act
    const saveBtn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    saveBtn.click();

    // Assert — creates with the editable value, not null
    expect((emitted as CreateRepositoryRequest).maxConcurrentWorkers).toBe(3);
  });

  it('should emit default maxConcurrentWorkers (1) when field is cleared in create mode', () => {
    // Arrange
    const { el, component, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE,
    });
    let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
    component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });

    // Select account and pick repo
    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();
    const option = el.querySelector('[role="option"]') as HTMLElement;
    option.click();
    fixture.detectChanges();

    // Clear workers field
    const workersInput = el.querySelector('#repository-max-workers') as HTMLInputElement;
    workersInput.value = '';
    workersInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Act
    const saveBtn = el.querySelector('.repository-form__save-btn') as HTMLButtonElement;
    saveBtn.click();

    // Assert — empty emits default of 1
    expect((emitted as CreateRepositoryRequest).maxConcurrentWorkers).toBe(1);
  });

  it('should label the active toggle "Monitor this repository" in edit mode', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const label = el.querySelector('label[for="repository-active"]');
    expect(label?.textContent?.trim()).toBe('Monitor this repository');
  });

  it('should describe the active toggle with a hint that says webhook deliveries are ignored', () => {
    // Arrange

    // Act
    const { el } = setup({ repository: MOCK_REPOSITORY });

    // Assert
    const hintId = el.querySelector('#repository-active')?.getAttribute('aria-describedby');
    expect(hintId).toBe('repository-active-hint');
    expect(el.querySelector(`#${hintId}`)?.textContent).toContain('webhook');
  });

  it('should show the same active toggle hint whether the toggle is on or off', () => {
    // Arrange
    const expected =
      'Turn this off to pause all issue detection for this repository. Scheduled polls stop and webhook deliveries are ignored. Issues already queued still run and open pull requests. To use webhooks, leave this on: polling then slows to the backstop interval.';
    const { fixture, el } = setup({ repository: MOCK_REPOSITORY });
    const hintWhenOn = el.querySelector('#repository-active-hint')?.textContent?.trim();
    const toggle = el.querySelector('#repository-active') as HTMLInputElement;

    // Act
    toggle.click();
    fixture.detectChanges();

    // Assert
    expect(toggle.checked).toBe(false);
    expect(hintWhenOn).toBe(expected);
    expect(el.querySelector('#repository-active-hint')?.textContent?.trim()).toBe(expected);
  });

  // Cycle 41: sorted order — pushable repos come before unpushable repos in listbox
  it('should render pushable repos before unpushable repos in listbox regardless of input order', () => {
    // Arrange — input order: readonly first, writable second
    const repos: AvailableRepository[] = [
      { slug: 'my-org/readonly-repo', isPrivate: false, canPush: false, isMonitored: false },
      { slug: 'my-org/writable-repo', isPrivate: false, canPush: true, isMonitored: false },
    ];
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: repos,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert — writable-repo appears first despite being second in input
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    expect(options[0].textContent).toContain('my-org/writable-repo');
    expect(options[1].textContent).toContain('my-org/readonly-repo');
  });

  // Cycle 42: group header appears before the first unpushable option
  it('should render a group header before the first unpushable option', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MIXED,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert — group header is present in the listbox with count
    const groupHeader = el.querySelector('.repository-form__picker-group-header');
    expect(groupHeader).toBeTruthy();
    expect(groupHeader?.textContent?.trim()).toBe('No push access (1)');
  });

  // Cycle 43: group note shows the noPushAccessExplanation below the group header
  it('should render group note with noPushAccessExplanation text below group header', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MIXED,
      hasClaims: true,
      noPushAccessExplanation: GITHUB_EXPLANATION,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert — group note appears with the explanation text
    const groupNote = el.querySelector('.repository-form__picker-group-note');
    expect(groupNote).toBeTruthy();
    expect(groupNote?.textContent?.trim()).toBe(GITHUB_EXPLANATION);
  });

  // Cycle 44: no group header when all repos are pushable
  it('should not render group header when all available repos are pushable', () => {
    // Arrange — all repos have canPush=true
    const allPushable: AvailableRepository[] = [
      { slug: 'my-org/repo-a', isPrivate: false, canPush: true, isMonitored: false },
      { slug: 'my-org/repo-b', isPrivate: false, canPush: true, isMonitored: false },
    ];
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: allPushable,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Assert — no group header when no unpushable repos
    const groupHeader = el.querySelector('.repository-form__picker-group-header');
    expect(groupHeader).toBeNull();
  });

  // Cycle 45: unpushable options carry aria-describedby pointing to the group note id (Finding J)
  it('should render aria-describedby pointing to the group note on unpushable options', () => {
    // Arrange
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: MOCK_AVAILABLE_MIXED,
      hasClaims: true,
      noPushAccessExplanation: GITHUB_EXPLANATION,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;
    const groupNote = el.querySelector('.repository-form__picker-group-note');

    // Assert — pushable option has no aria-describedby; unpushable option points to the note
    expect(options[0].getAttribute('aria-describedby')).toBeNull(); // writable
    expect(options[1].getAttribute('aria-describedby')).toBe('repo-nopush-note'); // read-only
    expect(groupNote?.id).toBe('repo-nopush-note');
  });

  it('should not render aria-describedby on a pushable option', () => {
    // Arrange
    const allPushable: AvailableRepository[] = [
      { slug: 'my-org/repo-a', isPrivate: false, canPush: true, isMonitored: false },
    ];
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: allPushable,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;

    // Assert — pushable option has no aria-describedby
    expect(options[0].getAttribute('aria-describedby')).toBeNull();
  });

  // Cycle 38: aria-selected is always a boolean on every role="option" (WCAG 4.1.2)
  it('should render aria-selected as "false" (not absent) on disabled and monitored options', () => {
    // Arrange — list: [monitored@0, selectable@1, readonly@2]
    const repos: AvailableRepository[] = [
      { slug: 'my-org/monitored-repo', isPrivate: false, canPush: true, isMonitored: true },
      { slug: 'my-org/selectable-repo', isPrivate: false, canPush: true, isMonitored: false },
      { slug: 'my-org/readonly-repo', isPrivate: false, canPush: false, isMonitored: false },
    ];
    const { el, fixture } = setup({
      repository: null,
      accounts: [MOCK_ACCOUNT],
      availableRepositories: repos,
      hasClaims: true,
    });

    const select = el.querySelector('#repository-account') as HTMLSelectElement;
    select.value = MOCK_ACCOUNT.id;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const combobox = el.querySelector('[role="combobox"]') as HTMLInputElement;
    combobox.click();
    fixture.detectChanges();

    // Act
    const options = el.querySelectorAll('[role="option"]') as NodeListOf<HTMLElement>;

    // Assert — every option carries aria-selected (never null/absent)
    options.forEach(option => {
      const ariaSelected = option.getAttribute('aria-selected');
      expect(ariaSelected).not.toBeNull();
      expect(ariaSelected === 'true' || ariaSelected === 'false').toBe(true);
    });
    // Monitored option: aria-selected="false" (not selected, not selectable)
    expect(options[0].getAttribute('aria-selected')).toBe('false');
    // Selectable option (not yet selected): aria-selected="false"
    expect(options[1].getAttribute('aria-selected')).toBe('false');
    // Readonly option: aria-selected="false"
    expect(options[2].getAttribute('aria-selected')).toBe('false');
  });
  describe('apply branch rules, in-flight and outcome', () => {
    const OUTCOME: CreateRepositoryResponse = {
      repository: { ...MOCK_REPOSITORY, eligibility: { status: 'ineligible', violations: [], warnings: [], reason: null } },
      branchRules: {
        kind: 'skipped',
        reason: 'unverifiable',
        settingsUrl: 'https://github.com/my-org/my-repo/settings/rules',
        detail: null,
      },
    };

    function pickRepo(el: HTMLElement, fixture: ReturnType<typeof setup>['fixture']) {
      const select = el.querySelector('#repository-account') as HTMLSelectElement;
      select.value = MOCK_ACCOUNT.id;
      select.dispatchEvent(new Event('change'));
      fixture.detectChanges();
      (el.querySelector('[role="combobox"]') as HTMLInputElement).click();
      fixture.detectChanges();
      (el.querySelector('[role="option"]') as HTMLElement).click();
      fixture.detectChanges();
    }

    it('should render an "Apply branch rules" checkbox, checked by default, in add mode', () => {
      // Arrange / Act
      const { el } = setup({ repository: null });

      // Assert
      const checkbox = el.querySelector('#repository-apply-branch-rules') as HTMLInputElement;
      expect(checkbox).toBeTruthy();
      expect(checkbox.type).toBe('checkbox');
      expect(checkbox.checked).toBe(true);
      expect(el.querySelector('label[for="repository-apply-branch-rules"]')?.textContent).toContain('Apply branch rules');
    });

    it('should say the branch rules are added with the account token', () => {
      // Arrange / Act
      const { el } = setup({ repository: null });

      // Assert
      expect(el.querySelector('#repository-apply-branch-rules-hint')?.textContent?.trim()).toBe(
        'If the default branch is missing the rules eligibility requires, Foundry adds them using the account token.',
      );
    });

    it('should not render the "Apply branch rules" checkbox in edit mode', () => {
      // Arrange / Act
      const { el } = setup({ repository: MOCK_REPOSITORY });

      // Assert
      expect(el.querySelector('#repository-apply-branch-rules')).toBeFalsy();
    });

    it('should emit applyBranchRules: false when the checkbox is cleared', () => {
      // Arrange
      const { el, component, fixture } = setup({ repository: null, accounts: [MOCK_ACCOUNT], availableRepositories: MOCK_AVAILABLE });
      let emitted: CreateRepositoryRequest | UpdateRepositoryRequest | undefined;
      component.save.subscribe((v: CreateRepositoryRequest | UpdateRepositoryRequest) => { emitted = v; });
      pickRepo(el, fixture);
      const checkbox = el.querySelector('#repository-apply-branch-rules') as HTMLInputElement;
      checkbox.checked = false;
      checkbox.dispatchEvent(new Event('change'));
      fixture.detectChanges();

      // Act
      (el.querySelector('.repository-form__save-btn') as HTMLButtonElement).click();

      // Assert
      expect((emitted as CreateRepositoryRequest).applyBranchRules).toBe(false);
    });

    it('should show the indeterminate "Adding…" indicator while an add is in flight', () => {
      // Arrange / Act
      const { el } = setup({ repository: null, saving: true });

      // Assert
      const progress = el.querySelector('fd-repository-add-progress');
      expect(progress).toBeTruthy();
      expect(progress?.textContent).toContain('Adding…');
      expect(el.querySelector('fd-repository-add-outcome')).toBeFalsy();
    });

    it('should not show the "Adding…" indicator in edit mode or when idle', () => {
      // Arrange / Act
      const edit = setup({ repository: MOCK_REPOSITORY, saving: true });
      const idle = setup({ repository: null, saving: false });

      // Assert
      expect(edit.el.querySelector('fd-repository-add-progress')).toBeFalsy();
      expect(idle.el.querySelector('fd-repository-add-progress')).toBeFalsy();
    });

    it('should replace the form with the outcome checklist and a Done button once the response arrives', () => {
      // Arrange / Act
      const { el } = setup({ repository: null, outcome: OUTCOME });

      // Assert
      expect(el.querySelector('fd-repository-add-outcome')).toBeTruthy();
      expect(el.querySelector('.repository-form__outcome-heading')?.textContent).toContain(MOCK_REPOSITORY.slug);
      expect(el.querySelector('#repository-account')).toBeFalsy();
      expect(el.querySelector('.repository-form__cancel-link')).toBeFalsy();
      expect(el.querySelector('fd-repository-add-progress')).toBeFalsy();
      const link = el.querySelector('a.repository-add-outcome__settings-link') as HTMLAnchorElement;
      expect(link.getAttribute('href')).toBe(OUTCOME.branchRules.settingsUrl);
      expect(el.querySelector('.repository-form__done-btn')?.textContent?.trim()).toBe('Done');
    });

    it('should emit done when the Done button is clicked', () => {
      // Arrange
      const { el, component } = setup({ repository: null, outcome: OUTCOME });
      let done = false;
      component.done.subscribe(() => (done = true));

      // Act
      (el.querySelector('.repository-form__done-btn') as HTMLButtonElement).click();

      // Assert
      expect(done).toBe(true);
    });
  });
});
