import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideFakeHubs } from '../../../core/testing/fake-hub-transport';
import { SetupReposStepComponent } from './setup-repos-step';
import {
  AvailableRepository,
  BranchRulesOutcome,
  CreateRepositoryResponse,
} from '../../settings/repositories/repository.model';

const ACCOUNT_ID = 'account-1';

/** Repo-picker checkboxes only — excludes the batch-level "Apply branch rules" checkbox. */
const REPO_CHECKBOXES = '.setup-repos-step__repo-list input[type="checkbox"]';

function createdResponse(
  slug: string,
  branchRules: BranchRulesOutcome = { kind: 'applied', reason: null, settingsUrl: null, detail: null },
): CreateRepositoryResponse {
  return {
    repository: {
      id: `id-${slug}`,
      slug,
      accountId: ACCOUNT_ID,
      accountName: 'acc',
      providerType: 'github',
      position: 0,
      pollIntervalSeconds: null,
      effectivePollIntervalSeconds: 300,
      pollIntervalIsDefault: true,
      isActive: true,
      maxConcurrentWorkers: 1,
      rebaseAfterRun: true,
      mergeWhenChecksPass: false,
      reviewPullRequests: true,
      branchRulesUnavailableOnPlan: false,
      lastPolledAt: null,
      eligibility: { status: 'eligible', violations: [], warnings: [], reason: null },
    },
    branchRules,
  };
}

const AVAILABLE_REPOS: AvailableRepository[] = [
  { slug: 'org/repo-alpha', isPrivate: false, canPush: true, isMonitored: false },
  { slug: 'org/repo-beta', isPrivate: true, canPush: true, isMonitored: false },
  { slug: 'org/repo-gamma', isPrivate: false, canPush: false, isMonitored: false },
];

const AVAILABLE_REPOS_WITH_NON_WRITABLE: AvailableRepository[] = [
  { slug: 'org/repo-alpha', isPrivate: false, canPush: true, isMonitored: false },
  { slug: 'org/repo-readonly', isPrivate: false, canPush: false, isMonitored: false },
];

const AVAILABLE_REPOS_WITH_MONITORED: AvailableRepository[] = [
  { slug: 'org/repo-monitored', isPrivate: false, canPush: true, isMonitored: true },
  { slug: 'org/repo-selectable', isPrivate: false, canPush: true, isMonitored: false },
  { slug: 'org/repo-readonly', isPrivate: false, canPush: false, isMonitored: false },
];

const AVAILABLE_REPOS_MONITORED_NO_PUSH: AvailableRepository[] = [
  { slug: 'org/repo-monitored-nopush', isPrivate: false, canPush: false, isMonitored: true },
  { slug: 'org/repo-selectable', isPrivate: false, canPush: true, isMonitored: false },
];

@Component({ template: '', standalone: true })
class StubIssuesComponent {}

function setup(accountId = ACCOUNT_ID) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [SetupReposStepComponent],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideFakeHubs(),
      provideRouter([{ path: 'issues', component: StubIssuesComponent }]),
    ],
  });

  const fixture = TestBed.createComponent(SetupReposStepComponent);
  fixture.componentRef.setInput('accountId', accountId);
  const httpMock = TestBed.inject(HttpTestingController);
  return { fixture, component: fixture.componentInstance, httpMock };
}

describe('SetupReposStepComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  // Cycle 1: renders search input, repo list, and action buttons
  it('should render a filter input, repo checkboxes, Back, Skip, and Finish buttons after loading', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('input[type="text"]')).toBeTruthy();
    expect(el.querySelectorAll(REPO_CHECKBOXES).length).toBe(3);
    expect(el.querySelector('button.setup-repos-step__back-btn')).toBeTruthy();
    expect(el.querySelector('button.setup-repos-step__skip-btn')).toBeTruthy();
    expect(el.querySelector('button.setup-repos-step__finish-btn')).toBeTruthy();
  });

  // Cycle 2: shows loading indicator while fetching repositories
  it('should show a loading indicator while repositories are being fetched', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.setup-repos-step__loading')).toBeTruthy();

    // Cleanup
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: [] });
  });

  // Cycle 2b: loading region uses fd-spinner at 16px (not hand-rolled span)
  it('should render fd-spinner at 16px diameter inside the loading region', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act — detectChanges while HTTP is still in-flight (loading state)
    fixture.detectChanges();

    // Assert — fd-spinner is rendered inside the loading region
    const el = fixture.nativeElement as HTMLElement;
    const spinner = el.querySelector('.setup-repos-step__loading fd-spinner');
    expect(spinner).toBeTruthy();
    // The inner span carries the [size] binding — assert 16px
    const innerSpan = (spinner as HTMLElement).querySelector('span.spinner') as HTMLElement;
    expect(innerSpan).toBeTruthy();
    expect(innerSpan.style.width).toBe('16px');
    expect(innerSpan.style.height).toBe('16px');

    // Cleanup
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: [] });
  });

  // Cycle 3: Finish button is disabled when no repos are selected
  it('should disable the Finish button when no repositories are selected', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    expect(finishBtn.disabled).toBe(true);
  });

  // Cycle 4: selecting a checkbox enables the Finish button
  it('should enable the Finish button when at least one repository is selected', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const checkbox = el.querySelectorAll(REPO_CHECKBOXES)[0] as HTMLInputElement;
    checkbox.checked = true;
    checkbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    expect(finishBtn.disabled).toBe(false);
  });

  // Cycle 5: filter narrows the displayed repository list
  it('should filter the repository list based on the text filter input', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const filterInput = el.querySelector('input[type="text"]') as HTMLInputElement;
    filterInput.value = 'alpha';
    filterInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    // Assert
    expect(el.querySelectorAll(REPO_CHECKBOXES).length).toBe(1);
    const label = el.querySelector('.setup-repos-step__repo-slug');
    expect(label?.textContent).toContain('alpha');
  });

  // Cycle 6: clicking Finish calls createRepository for each selected repo sequentially
  it('should call createRepository for each selected repository when Finish is clicked', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const checkboxes = el.querySelectorAll(REPO_CHECKBOXES) as NodeListOf<HTMLInputElement>;
    checkboxes[0].checked = true;
    checkboxes[0].dispatchEvent(new Event('change'));
    checkboxes[1].checked = true;
    checkboxes[1].dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    finishBtn.click();
    fixture.detectChanges();

    // Assert — repositories are created sequentially, one at a time
    const req1 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
    expect(req1.request.method).toBe('POST');
    req1.flush(createdResponse(req1.request.body.slug));
    fixture.detectChanges();

    const req2 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
    expect(req2.request.method).toBe('POST');
    req2.flush(createdResponse(req2.request.body.slug));
    fixture.detectChanges();

    // Both slugs should have been sent
    const slugs = [req1.request.body.slug, req2.request.body.slug].sort();
    expect(slugs).toEqual(['org/repo-alpha', 'org/repo-beta'].sort());
  });

  // Cycle 7: Finish button is disabled while saving
  it('should disable the Finish button while creation is in progress', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const checkbox = el.querySelectorAll(REPO_CHECKBOXES)[0] as HTMLInputElement;
    checkbox.checked = true;
    checkbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    finishBtn.click();
    fixture.detectChanges();

    // Assert
    expect(finishBtn.disabled).toBe(true);

    // Cleanup
    const req = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
    req.flush(createdResponse('org/repo-alpha'));
  });

  // Cycle 8: Back button emits back output
  it('should emit the back event when the Back button is clicked', () => {
    // Arrange
    const { fixture, component, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    let emitted = false;
    component.back.subscribe(() => (emitted = true));

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const btn = el.querySelector('button.setup-repos-step__back-btn') as HTMLButtonElement;
    btn.click();
    fixture.detectChanges();

    // Assert
    expect(emitted).toBe(true);
  });

  it('should hide the Back button when showBack is false', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.componentRef.setInput('showBack', false);

    // Act
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('button.setup-repos-step__back-btn')).toBeNull();
    expect(el.querySelector('button.setup-repos-step__skip-btn')).toBeTruthy();
  });

  it('should make its heading programmatically focusable', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });

    // Assert
    const heading = (fixture.nativeElement as HTMLElement).querySelector('h2');
    expect(heading?.getAttribute('tabindex')).toBe('-1');
  });

  // Cycle 9: Skip button emits complete output without creating repos
  it('should emit the complete event and not call createRepository when Skip is clicked', () => {
    // Arrange
    const { fixture, component, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    let emitted = false;
    component.complete.subscribe(() => (emitted = true));

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const btn = el.querySelector('button.setup-repos-step__skip-btn') as HTMLButtonElement;
    btn.click();
    fixture.detectChanges();

    // Assert
    expect(emitted).toBe(true);
    httpMock.expectNone(`/api/accounts/${ACCOUNT_ID}/repositories`);
  });

  // Cycle 9b: Finish button emits complete output after successful repository creation
  it('should emit the complete event after all repositories are created successfully', () => {
    // Arrange
    const { fixture, component, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    let emitted = false;
    component.complete.subscribe(() => (emitted = true));

    const el = fixture.nativeElement as HTMLElement;
    const checkbox = el.querySelectorAll(REPO_CHECKBOXES)[0] as HTMLInputElement;
    checkbox.checked = true;
    checkbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    finishBtn.click();
    fixture.detectChanges();

    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`).flush(createdResponse('org/repo-alpha'));
    fixture.detectChanges();

    // Assert — the outcome is shown first; complete is emitted only when the operator continues
    expect(emitted).toBe(false);
    expect(finishBtn.textContent?.trim()).toBe('Continue');
    expect(finishBtn.disabled).toBe(false);

    finishBtn.click();
    fixture.detectChanges();
    expect(emitted).toBe(true);
  });

  // Cycle 10: shows error message when load fails
  it('should display an error message when loading repositories fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('.setup-repos-step__load-error')).toBeTruthy();
    expect(el.querySelector('.setup-repos-step__load-error')?.textContent?.trim()).toBeTruthy();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: `/api/accounts/${ACCOUNT_ID}/repositories/available-repositories` }));
  });

  // Cycle 11: shows progress indicator during creation
  it('should show a progress indicator while repositories are being created', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const checkbox = el.querySelectorAll(REPO_CHECKBOXES)[0] as HTMLInputElement;
    checkbox.checked = true;
    checkbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    finishBtn.click();
    fixture.detectChanges();

    // Assert — the in-flight row shows the indeterminate "Adding…" indicator, not a spinner
    const row = el.querySelector('[data-slug="org/repo-alpha"]') as HTMLElement;
    expect(row.querySelector('fd-repository-add-progress')).toBeTruthy();
    expect(row.textContent).toContain('Adding…');
    expect(row.querySelector('fd-spinner')).toBeFalsy();
    expect(row.querySelector('fd-repository-add-outcome')).toBeFalsy();

    // Cleanup
    const req = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
    req.flush(createdResponse('org/repo-alpha'));
  });

  // Cycle 12: shows save error message when creation fails
  it('should show an error message when creating repositories fails', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const checkbox = el.querySelectorAll(REPO_CHECKBOXES)[0] as HTMLInputElement;
    checkbox.checked = true;
    checkbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    finishBtn.click();
    fixture.detectChanges();

    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`).flush('Repo already exists', {
      status: 409,
      statusText: 'Conflict',
    });
    fixture.detectChanges();

    // Assert
    expect(el.querySelector('.setup-repos-step__save-error')?.textContent?.trim()).toBeTruthy();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${ACCOUNT_ID}/repositories` }));
  });

  // Cycle 13: error message includes partial success count when some repos fail
  it('should include a count of successful repositories in the error message on partial failure', () => {
    // Arrange — select both writable repos; repo-gamma (index 2) is disabled so its change is ignored
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const checkboxes = el.querySelectorAll(REPO_CHECKBOXES) as NodeListOf<HTMLInputElement>;
    checkboxes[0].checked = true;
    checkboxes[0].dispatchEvent(new Event('change'));
    checkboxes[1].checked = true;
    checkboxes[1].dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Act
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    finishBtn.click();
    fixture.detectChanges();

    // Repositories are created sequentially — first succeeds, second fails
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`).flush(createdResponse('org/repo-alpha'));
    fixture.detectChanges();

    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`).flush('Server Error', {
      status: 500,
      statusText: 'Internal Server Error',
    });
    fixture.detectChanges();

    // Assert
    const errorText = el.querySelector('.setup-repos-step__save-error')?.textContent?.trim() ?? '';
    expect(errorText).toContain('1 of 2');
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: `/api/accounts/${ACCOUNT_ID}/repositories` }));
  });

  // Cycle 14: non-writable repos render disabled with reason
  it('should render a disabled checkbox for non-writable repositories', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: AVAILABLE_REPOS_WITH_NON_WRITABLE });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const checkboxes = el.querySelectorAll(REPO_CHECKBOXES) as NodeListOf<HTMLInputElement>;
    expect(checkboxes[0].disabled).toBe(false);
    expect(checkboxes[1].disabled).toBe(true);
  });

  it('should render the no-write-access reason for non-writable repositories', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: AVAILABLE_REPOS_WITH_NON_WRITABLE, noPushAccessExplanation: 'no write access — token lacks push or SSO not authorized' });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;
    const readonlyItem = items[1];
    const reason = readonlyItem.querySelector('.setup-repos-step__repo-reason');
    expect(reason).toBeTruthy();
    expect(reason?.textContent).toContain('no write access');
  });

  it('should render a disabled modifier class on non-writable repo items', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: AVAILABLE_REPOS_WITH_NON_WRITABLE });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;
    expect(items[0].classList.contains('setup-repos-step__repo-item--disabled')).toBe(false);
    expect(items[1].classList.contains('setup-repos-step__repo-item--disabled')).toBe(true);
  });

  it('should not add a non-writable slug to the selection when a programmatic change event fires on its checkbox', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: AVAILABLE_REPOS_WITH_NON_WRITABLE });
    fixture.detectChanges();

    // Act — dispatch a programmatic change event on the disabled (non-writable) checkbox
    const el = fixture.nativeElement as HTMLElement;
    const checkboxes = el.querySelectorAll(REPO_CHECKBOXES) as NodeListOf<HTMLInputElement>;
    const readonlyCheckbox = checkboxes[1];
    readonlyCheckbox.checked = true;
    readonlyCheckbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    // Assert — Finish button stays disabled because nothing was added to the selection
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    expect(finishBtn.disabled).toBe(true);
  });

  // Fix C: screen-reader double-announcement — visible reason span must be aria-hidden, sr-only span carries the id
  it('should render the visible reason span with aria-hidden="true" for non-writable repos', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: AVAILABLE_REPOS_WITH_NON_WRITABLE });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;
    const readonlyItem = items[1];
    const visibleReason = readonlyItem.querySelector('.setup-repos-step__repo-reason');
    expect(visibleReason?.getAttribute('aria-hidden')).toBe('true');
  });

  it('should render a sr-only sibling with the reason text carrying the id referenced by aria-describedby', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: AVAILABLE_REPOS_WITH_NON_WRITABLE, noPushAccessExplanation: 'no write access — token lacks push or SSO not authorized' });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const checkboxes = el.querySelectorAll(REPO_CHECKBOXES) as NodeListOf<HTMLInputElement>;
    const disabledCheckbox = checkboxes[1];
    const describedById = disabledCheckbox.getAttribute('aria-describedby');
    expect(describedById).toBeTruthy();
    const srOnlySpan = el.querySelector(`#${describedById}`);
    expect(srOnlySpan).toBeTruthy();
    expect(srOnlySpan?.classList.contains('sr-only')).toBe(true);
    expect(srOnlySpan?.textContent).toContain('no write access');
  });

  // Bug fix: replaceAll — nested-group slug (two slashes) must produce a slash-free id
  it('should produce matching, slash-free aria-describedby and id for a non-writable repo with a nested-group slug', () => {
    // Arrange
    const nestedGroupRepos: AvailableRepository[] = [
      { slug: 'group/subgroup/project', isPrivate: false, canPush: false, isMonitored: false },
    ];
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: nestedGroupRepos });
    fixture.detectChanges();

    // Assert
    const el = fixture.nativeElement as HTMLElement;
    const checkbox = el.querySelector('input[type="checkbox"]') as HTMLInputElement;
    const describedById = checkbox.getAttribute('aria-describedby') ?? '';
    expect(describedById).toBeTruthy();
    expect(describedById).not.toContain('/');
    const srOnlySpan = el.querySelector(`#${describedById}`);
    expect(srOnlySpan).toBeTruthy();
    expect(srOnlySpan?.id).not.toContain('/');
    expect(srOnlySpan?.id).toBe(describedById);
  });

  it('should render all non-writable repos (not empty state) when all repos lack push access', () => {
    // Arrange
    const allReadonly: AvailableRepository[] = [
      { slug: 'org/readonly-a', isPrivate: false, canPush: false, isMonitored: false },
      { slug: 'org/readonly-b', isPrivate: false, canPush: false, isMonitored: false },
    ];
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: allReadonly });
    fixture.detectChanges();

    // Assert — both entries visible, no empty state
    const el = fixture.nativeElement as HTMLElement;
    const checkboxes = el.querySelectorAll(REPO_CHECKBOXES);
    expect(checkboxes.length).toBe(2);
    const emptyEl = el.querySelector('.setup-repos-step__repo-empty');
    expect(emptyEl).toBeNull();
  });

  // Cycle 17: monitored row — non-label wrapper (div), check replaces checkbox, sr-only "already monitored", non-toggleable
  it('should render a div (not a label) as the row wrapper for a monitored repository', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: AVAILABLE_REPOS_WITH_MONITORED });
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;
    const monitoredItem = items[0];
    const selectableItem = items[1];

    // Assert — monitored row uses div, not label (WCAG 1.3.1: label must wrap a form control)
    const monitoredWrapper = monitoredItem.querySelector('.setup-repos-step__repo-label');
    expect(monitoredWrapper?.tagName.toLowerCase()).toBe('div');
    // Selectable row still uses label (it wraps a checkbox)
    const selectableWrapper = selectableItem.querySelector('.setup-repos-step__repo-label');
    expect(selectableWrapper?.tagName.toLowerCase()).toBe('label');
  });

  it('should render a green check (not a checkbox) for a monitored repository', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: AVAILABLE_REPOS_WITH_MONITORED });
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;
    const monitoredItem = items[0];

    // Assert — no checkbox inside gutter for monitored row
    const gutter = monitoredItem.querySelector('.setup-repos-step__repo-gutter');
    expect(gutter).toBeTruthy();
    const checkbox = gutter?.querySelector('input[type="checkbox"]');
    expect(checkbox).toBeNull();
    // Check mark element rendered instead
    const check = gutter?.querySelector('.setup-repos-step__repo-check');
    expect(check).toBeTruthy();
  });

  it('should render sr-only "already monitored" text for a monitored repository without a leading comma', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: AVAILABLE_REPOS_WITH_MONITORED });
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;
    const monitoredItem = items[0];

    // Assert — no leading comma (AT would speak "comma" before the label)
    const srOnlySpan = monitoredItem.querySelector('.sr-only');
    expect(srOnlySpan?.textContent?.trim()).toBe('already monitored');
  });

  it('should not toggle a monitored repository when its onToggle is invoked programmatically', () => {
    // Arrange
    const { fixture, httpMock, component } = setup();
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: AVAILABLE_REPOS_WITH_MONITORED });
    fixture.detectChanges();

    // Act — programmatically call onToggle for the monitored repo
    component.onToggle('org/repo-monitored', true);
    fixture.detectChanges();

    // Assert — Finish button stays disabled because monitored repo can't be selected
    const el = fixture.nativeElement as HTMLElement;
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    expect(finishBtn.disabled).toBe(true);
  });

  // Cycle 18: read-only row gating — existing "no write access" reason still appears when !isMonitored
  it('should render disabled checkbox and reason for a read-only non-monitored repository', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: AVAILABLE_REPOS_WITH_MONITORED, noPushAccessExplanation: 'no write access — token lacks push or SSO not authorized' });
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;
    const readonlyItem = items[2]; // 3rd item: org/repo-readonly (canPush=false, isMonitored=false)

    // Assert — has disabled checkbox in gutter, has reason text, no check mark
    const gutter = readonlyItem.querySelector('.setup-repos-step__repo-gutter');
    expect(gutter).toBeTruthy();
    const checkbox = gutter?.querySelector('input[type="checkbox"]') as HTMLInputElement;
    expect(checkbox).toBeTruthy();
    expect(checkbox.disabled).toBe(true);
    const check = gutter?.querySelector('.setup-repos-step__repo-check');
    expect(check).toBeNull();
    const reason = readonlyItem.querySelector('.setup-repos-step__repo-reason');
    expect(reason).toBeTruthy();
    expect(reason?.textContent).toContain('no write access');
  });

  // Cycle 19: monitored wins precedence — !canPush && isMonitored shows check + sr-text, no reason
  it('should show check and sr-text (not reason) for a !canPush && isMonitored repository', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: AVAILABLE_REPOS_MONITORED_NO_PUSH });
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;
    const monitoredNoPushItem = items[0];

    // Assert — monitored wins: check rendered, no "no write access" reason
    const check = monitoredNoPushItem.querySelector('.setup-repos-step__repo-check');
    expect(check).toBeTruthy();
    const reason = monitoredNoPushItem.querySelector('.setup-repos-step__repo-reason');
    expect(reason).toBeNull();
    const srText = monitoredNoPushItem.querySelector('.sr-only');
    expect(srText?.textContent).toContain('already monitored');
  });

  // Cycle 20: gutter alignment — all rows (monitored, selectable, read-only) have gutter cell
  it('should render gutter cells on all row types for alignment', () => {
    // Arrange
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: AVAILABLE_REPOS_WITH_MONITORED });
    fixture.detectChanges();

    // Act
    const el = fixture.nativeElement as HTMLElement;
    const items = el.querySelectorAll('.setup-repos-step__repo-item') as NodeListOf<HTMLElement>;

    // Assert — every row has a gutter element with aria-hidden
    items.forEach(item => {
      const gutter = item.querySelector('.setup-repos-step__repo-gutter');
      expect(gutter).toBeTruthy();
      expect(gutter?.getAttribute('aria-hidden')).toBe('true');
    });
  });

  // Cycle 21: no-claims empty state — always-in-tree live region, never hidden/display:none
  it('should show "no claimed namespaces" message when hasClaims is false and list is empty', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: false, repositories: [] });
    fixture.detectChanges();

    // Assert — persistent role="status" element, never hidden, not inside the ul
    const el = fixture.nativeElement as HTMLElement;
    const emptyStatus = el.querySelector('.setup-repos-step__empty-status');
    expect(emptyStatus).toBeTruthy();
    expect(emptyStatus?.getAttribute('role')).toBe('status');
    // Must NOT use hidden attribute (would remove from a11y tree)
    expect(emptyStatus?.hasAttribute('hidden')).toBe(false);
    expect(emptyStatus?.textContent).toContain('no claimed namespaces');
    const repoList = el.querySelector('.setup-repos-step__repo-list');
    expect(repoList?.contains(emptyStatus)).toBe(false);
  });

  it('should have empty text content in the status region when repos are available (not in empty state)', () => {
    // Arrange — hasClaims: true + non-empty repos; status region should be silent
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    // Assert — status element always in DOM, never hidden, text is empty so it does not announce
    const el = fixture.nativeElement as HTMLElement;
    const emptyStatus = el.querySelector('.setup-repos-step__empty-status');
    expect(emptyStatus).toBeTruthy();
    expect(emptyStatus?.hasAttribute('hidden')).toBe(false);
    expect(emptyStatus?.textContent?.trim()).toBe('');
  });

  // Cycle 22: claims-but-empty state — persistent live-region, never hidden
  it('should show "no repositories under claimed namespaces" when hasClaims is true but list is empty', () => {
    // Arrange
    const { fixture, httpMock } = setup();

    // Act
    fixture.detectChanges();
    httpMock
      .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
      .flush({ hasClaims: true, repositories: [] });
    fixture.detectChanges();

    // Assert — persistent role="status" element, never hidden, not inside the ul
    const el = fixture.nativeElement as HTMLElement;
    const emptyStatus = el.querySelector('.setup-repos-step__empty-status');
    expect(emptyStatus).toBeTruthy();
    expect(emptyStatus?.getAttribute('role')).toBe('status');
    expect(emptyStatus?.hasAttribute('hidden')).toBe(false);
    expect(emptyStatus?.textContent).toContain('claimed namespaces');
    expect(emptyStatus?.textContent).not.toContain('no claimed namespaces');
    const repoList = el.querySelector('.setup-repos-step__repo-list');
    expect(repoList?.contains(emptyStatus)).toBe(false);
  });

  // Cycle 16: error strings are truncated to 200 characters
  it('should truncate long server error strings to at most 200 characters in the error detail', () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { fixture, httpMock } = setup();
    fixture.detectChanges();
    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`).flush({ hasClaims: false, repositories: AVAILABLE_REPOS });
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const checkbox = el.querySelectorAll(REPO_CHECKBOXES)[0] as HTMLInputElement;
    checkbox.checked = true;
    checkbox.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const longError = 'A'.repeat(300);

    // Act
    const finishBtn = el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement;
    finishBtn.click();
    fixture.detectChanges();

    httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`).flush(longError, {
      status: 500,
      statusText: 'Internal Server Error',
    });
    fixture.detectChanges();

    // Assert — the raw error portion appended is at most 200 characters (full string may be longer due to the prefix)
    const errorText = el.querySelector('.setup-repos-step__save-error')?.textContent?.trim() ?? '';
    expect(errorText).toBeTruthy();
    // The error should not contain more than 200 A's (the raw error is truncated)
    expect((errorText.match(/A+/)?.[0] ?? '').length).toBeLessThanOrEqual(200);
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: `/api/accounts/${ACCOUNT_ID}/repositories` }));
  });
  describe('apply branch rules and per-row outcomes', () => {
    function selectAlphaAndBeta() {
      const ctx = setup();
      ctx.fixture.detectChanges();
      ctx.httpMock
        .expectOne(`/api/accounts/${ACCOUNT_ID}/repositories/available-repositories`)
        .flush({ hasClaims: true, repositories: AVAILABLE_REPOS });
      ctx.fixture.detectChanges();
      const el = ctx.fixture.nativeElement as HTMLElement;
      const checkboxes = el.querySelectorAll(REPO_CHECKBOXES) as NodeListOf<HTMLInputElement>;
      checkboxes[0].checked = true;
      checkboxes[0].dispatchEvent(new Event('change'));
      checkboxes[1].checked = true;
      checkboxes[1].dispatchEvent(new Event('change'));
      ctx.fixture.detectChanges();
      return { ...ctx, el };
    }

    function clickFinish(el: HTMLElement) {
      (el.querySelector('button.setup-repos-step__finish-btn') as HTMLButtonElement).click();
    }

    it('should render one batch-level "Apply branch rules" checkbox, checked by default', () => {
      // Arrange / Act
      const { el, httpMock } = selectAlphaAndBeta();

      // Assert
      const applies = el.querySelectorAll('input.setup-repos-step__apply-rules-checkbox') as NodeListOf<HTMLInputElement>;
      expect(applies.length).toBe(1);
      expect(applies[0].checked).toBe(true);
      expect(el.querySelector('.setup-repos-step__apply-rules')?.textContent).toContain('Apply branch rules');
      httpMock.expectNone(`/api/accounts/${ACCOUNT_ID}/repositories`);
    });

    it('should say the batch-level branch rules are added with the account token', () => {
      // Arrange / Act
      const { el, httpMock } = selectAlphaAndBeta();

      // Assert
      expect(el.querySelector('#setup-apply-branch-rules-hint')?.textContent?.trim()).toBe(
        'Applies to every repository added in this step. Where the default branch is missing the rules eligibility requires, Foundry adds them using the account token.',
      );
      httpMock.expectNone(`/api/accounts/${ACCOUNT_ID}/repositories`);
    });

    it('should send applyBranchRules: true on every create in the batch by default', () => {
      // Arrange
      const { fixture, el, httpMock } = selectAlphaAndBeta();

      // Act
      clickFinish(el);
      fixture.detectChanges();
      const req1 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req1.flush(createdResponse(req1.request.body.slug));
      fixture.detectChanges();
      const req2 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req2.flush(createdResponse(req2.request.body.slug));

      // Assert
      expect(req1.request.body.applyBranchRules).toBe(true);
      expect(req2.request.body.applyBranchRules).toBe(true);
    });

    it('should send applyBranchRules: false on every create when the batch checkbox is cleared', () => {
      // Arrange
      const { fixture, el, httpMock } = selectAlphaAndBeta();
      const apply = el.querySelector('input.setup-repos-step__apply-rules-checkbox') as HTMLInputElement;
      apply.checked = false;
      apply.dispatchEvent(new Event('change'));
      fixture.detectChanges();

      // Act
      clickFinish(el);
      fixture.detectChanges();
      const req1 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req1.flush(createdResponse(req1.request.body.slug, { kind: 'not-requested', settingsUrl: 'https://x/settings' }));
      fixture.detectChanges();
      const req2 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req2.flush(createdResponse(req2.request.body.slug, { kind: 'not-requested', settingsUrl: 'https://x/settings' }));

      // Assert
      expect(req1.request.body.applyBranchRules).toBe(false);
      expect(req2.request.body.applyBranchRules).toBe(false);
    });

    it('should disable the batch checkbox once the batch has started', () => {
      // Arrange
      const { fixture, el, httpMock } = selectAlphaAndBeta();

      // Act
      clickFinish(el);
      fixture.detectChanges();

      // Assert
      const apply = el.querySelector('input.setup-repos-step__apply-rules-checkbox') as HTMLInputElement;
      expect(apply.disabled).toBe(true);

      // Cleanup
      const req1 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req1.flush(createdResponse(req1.request.body.slug));
      fixture.detectChanges();
      const req2 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req2.flush(createdResponse(req2.request.body.slug));
    });

    it('should show each row its own outcome, including a failed branch-rules apply, without aborting the batch', () => {
      // Arrange
      const { fixture, el, httpMock } = selectAlphaAndBeta();
      const settingsUrl = 'https://github.com/org/repo/settings/rules';

      // Act — first row: added but branch-rules apply failed (still 201)
      clickFinish(el);
      fixture.detectChanges();
      const req1 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      const slug1 = req1.request.body.slug as string;
      req1.flush(createdResponse(slug1, { kind: 'failed', reason: 'insufficient-permission', settingsUrl, detail: 'Must have admin rights' }), { status: 201, statusText: 'Created' });
      fixture.detectChanges();

      // Assert — the second create is still issued; first row shows its outcome, second shows Adding…
      const req2 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      const slug2 = req2.request.body.slug as string;
      const row1 = el.querySelector(`[data-slug="${slug1}"]`) as HTMLElement;
      const row2 = el.querySelector(`[data-slug="${slug2}"]`) as HTMLElement;
      expect(row1.querySelector('fd-repository-add-outcome')).toBeTruthy();
      expect(row1.querySelector('[data-row="branch-rules"]')?.textContent).toContain('Failed');
      expect(row1.querySelector('a.repository-add-outcome__settings-link')?.getAttribute('href')).toBe(settingsUrl);
      expect(row2.querySelector('fd-repository-add-progress')).toBeTruthy();

      req2.flush(createdResponse(slug2));
      fixture.detectChanges();

      expect(row2.querySelector('[data-row="branch-rules"]')?.textContent).toContain('Applied');
      expect(el.querySelector('.setup-repos-step__save-error')?.textContent?.trim()).toBe('');
    });

    it('should show a skipped webhook registration with its reason but no link out of the wizard', () => {
      // Arrange
      const { fixture, el, httpMock } = selectAlphaAndBeta();

      // Act
      clickFinish(el);
      fixture.detectChanges();
      const req1 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      const slug1 = req1.request.body.slug as string;
      req1.flush({ ...createdResponse(slug1), webhook: { kind: 'skipped', reason: 'not-configured' } });
      fixture.detectChanges();

      // Assert
      const webhookRow = el.querySelector(`[data-slug="${slug1}"] [data-row="webhook"]`) as HTMLElement;
      expect(webhookRow.querySelector('.repository-add-outcome__status')?.textContent?.trim()).toBe('Not registered');
      expect(webhookRow.querySelector('.repository-add-outcome__reason')?.textContent).toContain('Dispatch settings');
      expect(webhookRow.querySelector('a')).toBeFalsy();

      // Cleanup
      const req2 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req2.flush(createdResponse(req2.request.body.slug));
    });

    it('should continue the batch after a create request fails and show the error on that row only', () => {
      // Arrange
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const { fixture, el, httpMock } = selectAlphaAndBeta();

      // Act
      clickFinish(el);
      fixture.detectChanges();
      const req1 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      const slug1 = req1.request.body.slug as string;
      req1.flush('Repo already exists', { status: 409, statusText: 'Conflict' });
      fixture.detectChanges();
      const req2 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      const slug2 = req2.request.body.slug as string;
      req2.flush(createdResponse(slug2));
      fixture.detectChanges();

      // Assert
      const row1 = el.querySelector(`[data-slug="${slug1}"]`) as HTMLElement;
      const row2 = el.querySelector(`[data-slug="${slug2}"]`) as HTMLElement;
      expect(row1.querySelector('.setup-repos-step__result-error')?.textContent).toContain('Not added');
      expect(row1.querySelector('fd-repository-add-outcome')).toBeFalsy();
      expect(row2.querySelector('fd-repository-add-outcome')).toBeTruthy();
      expect(el.querySelector('.setup-repos-step__save-error')?.textContent).toContain('1 of 2');
      expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 409, url: `/api/accounts/${ACCOUNT_ID}/repositories` }));
    });

    it('should not reveal any outcome before the response arrives', () => {
      // Arrange
      const { fixture, el, httpMock } = selectAlphaAndBeta();

      // Act
      clickFinish(el);
      fixture.detectChanges();

      // Assert
      expect(el.querySelector('fd-repository-add-outcome')).toBeFalsy();
      expect(el.querySelectorAll('fd-repository-add-progress').length).toBe(1);
      expect(el.querySelector('.setup-repos-step__result-queued')).toBeTruthy();

      // Cleanup
      const req1 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req1.flush(createdResponse(req1.request.body.slug));
      fixture.detectChanges();
      const req2 = httpMock.expectOne(`/api/accounts/${ACCOUNT_ID}/repositories`);
      req2.flush(createdResponse(req2.request.body.slug));
    });
  });
});
