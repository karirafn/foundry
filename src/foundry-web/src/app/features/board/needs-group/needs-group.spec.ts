import { Router, provideRouter } from '@angular/router';
import { Component, WritableSignal, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { IssueActionsService } from '../../issues/issue-actions.service';
import { IssueSummary } from '../../issues/issue.model';
import { ItemView } from '../board-state.service';
import { NeedsItem, buildBoardGroups } from '../board.model';
import { NeedsGroupComponent } from './needs-group';

const NOW = Date.parse('2026-01-01T12:00:00Z');
const PR = 'https://github.com/acme/api/pull/9';

function issue(id: string, overrides: Partial<IssueSummary> = {}): IssueSummary {
  return {
    id,
    issueNumber: Number(id.replace(/\D/g, '')),
    title: `Issue ${id}`,
    state: 'review',
    repositorySlug: 'acme/api',
    detectedAt: '2026-01-01T00:00:00Z',
    url: `https://github.com/acme/api/issues/${id}`,
    stage: 'review',
    needsAction: true,
    awaitsDispatch: false,
    waitsOnBlockers: false,
    runKind: null,
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T10:00:00Z',
    round: 1,
    providerType: 'github',
    pullRequestUrl: PR,
    lifecycle: [
      { step: 'checks', actor: 'code', status: 'done', phase: null },
      { step: 'your_review', actor: 'person', status: 'current', phase: 'needs_you' },
    ],
    ...overrides,
  };
}

function view(issues: readonly IssueSummary[]): ItemView<NeedsItem>[] {
  return buildBoardGroups(issues, [], []).needs.map((item) => ({
    ...item,
    phase: 'live',
    arrived: false,
    moved: false,
  }));
}

@Component({
  selector: 'fd-needs-group-host',
  imports: [NeedsGroupComponent],
  template: `<fd-needs-group
    [alerts]="[]"
    [items]="items()"
    [now]="now"
  />`,
})
class HostComponent {
  readonly items: WritableSignal<readonly ItemView<NeedsItem>[]> = signal([]);
  readonly now = NOW;
}

@Component({ template: '' })
class BlankComponent {}

function render(issues: readonly IssueSummary[]): ComponentFixture<HostComponent> {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([{ path: 'issues/:id', component: BlankComponent }]),
      {
        provide: WorkerSignalRService,
        useValue: { activeAgentCount: signal(0), agentActivityForIssue: () => null },
      },
      {
        provide: IssueActionsService,
        useValue: {
          pending: () => signal(false),
          pendingAction: () => signal(null),
          failure: () => signal(null),
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentInstance.items.set(view(issues));
  document.body.appendChild(fixture.nativeElement);
  fixture.detectChanges();
  return fixture;
}

function root(fixture: ComponentFixture<HostComponent>): HTMLElement {
  return fixture.nativeElement as HTMLElement;
}

function rowIds(fixture: ComponentFixture<HostComponent>): (string | null)[] {
  return [...root(fixture).querySelectorAll('.needs-group__rows fd-board-row')].map((row) =>
    row.getAttribute('data-issue-id'),
  );
}

function reviewRow(fixture: ComponentFixture<HostComponent>): HTMLElement {
  return root(fixture).querySelector<HTMLElement>('.needs-group__rows fd-board-row')!;
}

describe('NeedsGroupComponent', () => {
  afterEach(() => document.body.replaceChildren());

  it('renders every issue as a board row, in the order given, and none as a lifecycle row', () => {
    // Act
    const fixture = render([
      issue('i1', { state: 'failed', stage: 'implement' }),
      issue('i2', { checksOutcome: 'still_failing' }),
      issue('i3'),
    ]);

    // Assert
    expect(rowIds(fixture)).toEqual(['i1', 'i2', 'i3']);
    expect(root(fixture).querySelector('fd-lifecycle-row')).toBeNull();
  });

  it('orders by tone, then longest waiting, across all rows', () => {
    // Act
    const fixture = render([
      issue('i4', { enteredStateAt: '2026-01-01T11:00:00Z' }),
      issue('i3', { enteredStateAt: '2026-01-01T09:00:00Z', mergeOutcome: 'skipped' }),
      issue('i2', { enteredStateAt: '2026-01-01T11:00:00Z', reviewOutcome: 'skipped' }),
      issue('i1', { state: 'failed', stage: 'implement' }),
    ]);

    // Assert
    expect(rowIds(fixture)).toEqual(['i1', 'i3', 'i2', 'i4']);
  });

  it('counts every row', () => {
    // Act
    const fixture = render([issue('i1', { state: 'failed', stage: 'implement' }), issue('i2')]);

    // Assert
    expect(root(fixture).querySelector('.needs-group__count')?.textContent).toBe('2');
  });

  it('shows the reason, repository, title, bar and waiting time, in order', () => {
    // Act
    const fixture = render([issue('i7')]);

    // Assert
    const row = reviewRow(fixture);
    const reason = row.querySelector('.needs-group__reason');
    expect([reason?.textContent?.trim(), reason?.getAttribute('data-tone')]).toEqual([
      'PR ready',
      'ready',
    ]);
    const cells = [
      row.querySelector('.needs-group__reason'),
      row.querySelector('.board-row__repo'),
      row.querySelector('.board-row__title'),
      row.querySelector('fd-lifecycle-bar'),
      row.querySelector('.board-row__marker'),
    ];
    expect(cells.every((cell) => cell !== null)).toBe(true);
    for (let i = 1; i < cells.length; i++) {
      expect(
        cells[i - 1]!.compareDocumentPosition(cells[i]!) & Node.DOCUMENT_POSITION_FOLLOWING,
      ).toBeTruthy();
    }
    expect(row.querySelector('.board-row__marker')?.textContent?.trim()).toBe('waiting 2h');
  });

  it("names the provider's term on the reason and the action", () => {
    // Act
    const fixture = render([
      issue('i7', {
        providerType: 'gitlab',
        pullRequestUrl: 'https://gitlab.com/acme/api/-/merge_requests/9',
      }),
    ]);

    // Assert
    const row = reviewRow(fixture);
    expect(row.querySelector('.needs-group__reason')?.textContent?.trim()).toBe('MR ready');
    expect(row.querySelector('.row-action__btn')?.textContent).toContain('Open MR');
  });

  it('shows the explanation on line 2 and as the title description', () => {
    // Act
    const fixture = render([issue('i7', { reviewOutcome: 'skipped' })]);

    // Assert
    const row = reviewRow(fixture);
    const explanation = "Checks passed; the review didn't finish";
    expect(row.querySelector('.needs-group__why')?.textContent?.trim()).toBe(explanation);
    expect(row.querySelector('.needs-group__why')?.getAttribute('title')).toBe(explanation);
    const ids = row
      .querySelector('.board-row__title')!
      .getAttribute('aria-describedby')!
      .split(' ');
    const described = ids.map((id) => document.getElementById(id)?.textContent?.trim());
    expect(described).toContain(explanation);
  });

  it('opens a ready pull request in a new tab from the row action without opening the issue page', async () => {
    // Arrange
    const fixture = render([issue('i7')]);
    const link = reviewRow(fixture).querySelector<HTMLAnchorElement>('a.row-action__btn')!;
    document.addEventListener('click', (event) => event.preventDefault(), { once: true });

    // Act
    link.click();

    // Assert
    await fixture.whenStable();
    expect([link.href, link.target, link.textContent?.trim()]).toEqual([PR, '_blank', 'Open PR ↗']);
    expect(TestBed.inject(Router).url).toBe('/');
  });

  it('shows no action when a review failed', () => {
    // Act
    const fixture = render([issue('i7', { state: 'review_failed', needsAction: false })]);

    // Assert
    const row = reviewRow(fixture);
    expect(row.querySelector('.row-action__btn')).toBeNull();
    expect(row.querySelector('.needs-group__why')?.textContent?.trim()).not.toBe('');
  });

  it("opens the issue's page when the row is clicked elsewhere", async () => {
    // Arrange
    const fixture = render([issue('i7')]);
    const title = reviewRow(fixture).querySelector<HTMLAnchorElement>('.board-row__title')!;

    // Act
    title.click();
    await fixture.whenStable();

    // Assert
    expect(title.getAttribute('href')).toBe('/issues/i7');
    expect(TestBed.inject(Router).url).toBe('/issues/i7');
  });

  it('shows no line 2 on a row that is collapsing', () => {
    // Arrange
    const fixture = render([issue('i7')]);

    // Act
    fixture.componentInstance.items.set(
      view([issue('i7')]).map((i) => ({ ...i, phase: 'collapse' })),
    );
    fixture.detectChanges();

    // Assert
    const row = reviewRow(fixture);
    expect(row.querySelector('.needs-group__why')).toBeNull();
    expect(row.querySelector('.row-action__btn')).toBeNull();
    expect(row.querySelector('.board-row__marker')?.textContent?.trim()).toBe('Completed');
  });

  it('beacons the bar of a row that just arrived', () => {
    // Arrange
    const fixture = render([]);

    // Act
    fixture.componentInstance.items.set(view([issue('i7')]).map((i) => ({ ...i, arrived: true })));
    fixture.detectChanges();

    // Assert
    expect(reviewRow(fixture).querySelector('.bar')?.classList).toContain('bar--arriving');
  });
});
