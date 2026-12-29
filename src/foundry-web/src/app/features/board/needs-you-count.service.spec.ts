import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { IssueService } from '../issues/issue.service';
import { IssueSummary } from '../issues/issue.model';
import { summaryWith } from '../issue-page/side-column/side-column.fixture';
import { NeedsYouCountService } from './needs-you-count.service';

function setup(issues: IssueSummary[], initialLoading = false, loadError: string | null = null) {
  const fake = {
    issues: signal(issues),
    initialLoading: signal(initialLoading),
    loadError: signal(loadError),
  };
  TestBed.configureTestingModule({ providers: [{ provide: IssueService, useValue: fake }] });
  return { svc: TestBed.inject(NeedsYouCountService), fake };
}

describe('NeedsYouCountService', () => {
  it('counts needsAction issues and review_failed ones, but not others', () => {
    // Arrange
    const { svc } = setup([
      summaryWith({ id: 'a', needsAction: true }),
      summaryWith({ id: 'b', needsAction: false, state: 'review_failed' }),
      summaryWith({ id: 'c', needsAction: false, state: 'review' }),
    ]);

    // Act / Assert
    expect(svc.count()).toBe(2);
  });

  it('is zero when no issue needs a person', () => {
    expect(setup([summaryWith({ needsAction: false })]).svc.count()).toBe(0);
  });

  it('is null while the first load is running', () => {
    expect(setup([summaryWith({ needsAction: true })], true).svc.count()).toBeNull();
  });

  it('is null when the load failed', () => {
    expect(setup([], false, 'failed').svc.count()).toBeNull();
  });

  it('follows the list as an issue starts needing action', () => {
    // Arrange
    const { svc, fake } = setup([summaryWith({ needsAction: false })]);

    // Act
    fake.issues.set([summaryWith({ needsAction: true })]);

    // Assert
    expect(svc.count()).toBe(1);
  });
});
