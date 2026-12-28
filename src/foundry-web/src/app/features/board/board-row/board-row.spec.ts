import { Router, provideRouter } from '@angular/router';
import { Component, Signal, computed, inject } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { IssueSignalRService } from '../../../core/services/issue-signalr.service';
import { IssueSummary } from '../../issues/issue.model';
import { IssueService } from '../../issues/issue.service';
import { BoardRowComponent } from './board-row';

const BADGE_TEXT = 'Conflicts with the default branch — fix waits for #1688';

function issue(overrides: Partial<IssueSummary> = {}): IssueSummary {
  return {
    id: 'issue-1',
    issueNumber: 1689,
    title: 'The board shows a waiting conflict fix',
    state: 'review',
    repositorySlug: 'acme/foundry',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/acme/foundry/issues/1689',
    providerType: 'github',
    stage: 'review',
    needsAction: true,
    awaitsDispatch: false,
    waitsOnBlockers: false,
    runKind: null,
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T00:00:00Z',
    round: 1,
    ...overrides,
  };
}

@Component({
  selector: 'fd-board-row-host',
  imports: [BoardRowComponent],
  template: `<fd-board-row [issue]="issue" />`,
})
class StaticHostComponent {
  issue: IssueSummary = issue();
}

function render(summary: IssueSummary): HTMLElement {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture: ComponentFixture<StaticHostComponent> = TestBed.createComponent(StaticHostComponent);
  fixture.componentInstance.issue = summary;
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function badge(el: HTMLElement): HTMLElement | null {
  return el.querySelector<HTMLElement>('.board-row__conflict');
}

describe('BoardRowComponent conflict wait badge', () => {
  it('shows the full text when the fix waits for another issue', () => {
    // Act
    const el = render(issue({ conflictWaitsFor: 1688 }));

    // Assert
    expect(badge(el)?.textContent?.replace(/\s+/g, ' ').trim()).toBe(BADGE_TEXT);
  });

  it('links the holder number to its issue page in the same repository, in a new tab', () => {
    // Act
    const el = render(issue({ conflictWaitsFor: 1688 }));

    // Assert
    const link = badge(el)!.querySelector<HTMLAnchorElement>('a')!;
    expect([link.textContent?.trim(), link.getAttribute('href'), link.target, link.rel]).toEqual([
      '#1688',
      'https://github.com/acme/foundry/issues/1688',
      '_blank',
      'noopener noreferrer',
    ]);
  });

  it('links a GitLab holder to its issue page under the project', () => {
    // Act
    const el = render(
      issue({ conflictWaitsFor: 1688, url: 'https://gitlab.com/acme/group/foundry/-/issues/1689' }),
    );

    // Assert
    expect(badge(el)!.querySelector('a')!.getAttribute('href')).toBe(
      'https://gitlab.com/acme/group/foundry/-/issues/1688',
    );
  });

  it('shows the holder number as plain text when the issue url does not end in a number', () => {
    // Act
    const el = render(issue({ conflictWaitsFor: 1688, url: 'https://example.com/issue' }));

    // Assert
    expect([badge(el)!.querySelector('a'), badge(el)!.textContent?.replace(/\s+/g, ' ').trim()]).toEqual([
      null,
      BADGE_TEXT,
    ]);
  });

  it('names the badge with its full text and describes the row button with it', () => {
    // Act
    const el = render(issue({ conflictWaitsFor: 1688 }));

    // Assert
    const b = badge(el)!;
    const describedBy = el.querySelector('.board-row__title')!.getAttribute('aria-describedby')!.split(' ');
    expect([b.getAttribute('role'), b.getAttribute('aria-label'), describedBy.includes(b.id)]).toEqual([
      'note',
      BADGE_TEXT,
      true,
    ]);
  });

  it.each([
    ['null', { conflictWaitsFor: null }],
    ['absent', {}],
  ])('shows no badge and leaves the description unchanged when the field is %s', (_, overrides) => {
    // Act
    const el = render(issue(overrides));

    // Assert
    expect([badge(el), el.querySelector('.board-row__title')!.getAttribute('aria-describedby')]).toEqual([
      null,
      'board-row-issue-1-lead board-row-issue-1-repo board-row-issue-1-marker board-row-issue-1-why',
    ]);
  });
});

@Component({
  selector: 'fd-board-row-live-host',
  imports: [BoardRowComponent],
  template: `@if (issue(); as issue) {
    <fd-board-row [issue]="issue" />
  }`,
})
class LiveHostComponent {
  private readonly _issues: IssueService = inject(IssueService);
  readonly issue: Signal<IssueSummary | undefined> = computed(() => this._issues.issues()[0]);
}

describe('BoardRowComponent conflict wait badge on a live update', () => {
  it('disappears when an IssueUpdated summary clears conflictWaitsFor', () => {
    // Arrange
    const callbacks: Record<string, (data: IssueSummary) => void> = {};
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: IssueSignalRService,
          useValue: {
            on: (method: string, cb: (data: IssueSummary) => void) => {
              callbacks[method] = cb;
            },
            onReconnected: () => {},
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(LiveHostComponent);
    const el = fixture.nativeElement as HTMLElement;
    const service = TestBed.inject(IssueService);
    service.loadIssues();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/issues')
      .flush({ items: [issue({ conflictWaitsFor: 1688 })], nextCursor: null });
    fixture.detectChanges();
    const shownBefore = badge(el) !== null;

    // Act
    callbacks['IssueUpdated'](issue({ conflictWaitsFor: null }));
    fixture.detectChanges();

    // Assert
    expect([shownBefore, badge(el)]).toEqual([true, null]);
  });
});

@Component({
  selector: 'fd-board-row-origin-host',
  imports: [BoardRowComponent],
  template: `<fd-board-row [issue]="issue" origin="history"><span rowBar>bar</span></fd-board-row>`,
})
class OriginHostComponent {
  readonly issue: IssueSummary = issue();
}

describe('BoardRowComponent bar link', () => {
  it('wraps the projected bar in a link to the issue, hidden from assistive technology and Tab', () => {
    // Act
    const el = render(issue());

    // Assert
    const link = el.querySelector<HTMLAnchorElement>('a.board-row__bar-link')!;
    expect([
      link.getAttribute('href'),
      link.getAttribute('tabindex'),
      link.getAttribute('aria-hidden'),
    ]).toEqual(['/issues/issue-1', '-1', 'true']);
  });

  it("opens the issue's page with the title link's origin state when the bar is clicked", async () => {
    // Arrange
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: '**', children: [] }])] });
    const fixture: ComponentFixture<OriginHostComponent> = TestBed.createComponent(OriginHostComponent);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    // Act
    el.querySelector<HTMLAnchorElement>('a.board-row__bar-link')!.click();
    await fixture.whenStable();

    // Assert
    const router = TestBed.inject(Router);
    expect([router.url, router.lastSuccessfulNavigation()?.extras.state]).toEqual([
      '/issues/issue-1',
      { origin: 'history' },
    ]);
  });

  it('has no bar link on a row with no issue', () => {
    // Arrange
    TestBed.configureTestingModule({ providers: [provideRouter([])] });

    // Act
    const fixture = TestBed.createComponent(BoardRowComponent);
    fixture.detectChanges();

    // Assert
    expect(fixture.nativeElement.querySelector('.board-row__bar-link')).toBeNull();
    expect(fixture.nativeElement.querySelector('span.board-row__bar')).not.toBeNull();
  });
});
