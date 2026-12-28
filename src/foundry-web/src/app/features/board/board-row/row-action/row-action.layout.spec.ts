import { provideRouter } from '@angular/router';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { page } from 'vitest/browser';
import { WorkerSignalRService } from '../../../../core/services/worker-signalr.service';
import { IssueSummary } from '../../../issues/issue.model';
import { IssueService } from '../../../issues/issue.service';
import { ItemView } from '../../board-state.service';
import { NeedsItem, buildBoardGroups } from '../../board.model';
import { BoardRowComponent } from '../board-row';
import { RowActionComponent } from './row-action';

function failedItem(classification: string): ItemView<NeedsItem> {
  const issue: IssueSummary = {
    id: 'issue-873',
    issueNumber: 873,
    title: 'GraphQL reads record their rate-limit headroom from data.rateLimit',
    state: 'failed',
    repositorySlug: 'acme/foundry',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/acme/foundry/issues/873',
    failureClassification: classification,
    stage: 'implement',
    needsAction: true,
    awaitsDispatch: false,
    waitsOnBlockers: false,
    runKind: null,
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T00:00:00Z',
    round: 1,
    lifecycle: [
      { step: 'implement', actor: 'claude', status: 'current', phase: 'failed' },
      { step: 'publish', actor: 'code', status: 'upcoming', phase: null },
    ],
  };
  return {
    ...buildBoardGroups([issue], [], []).needs[0],
    phase: 'live',
    arrived: false,
    moved: false,
  };
}

@Component({
  selector: 'fd-row-action-layout-host',
  imports: [BoardRowComponent, RowActionComponent],
  // The board page's own padding, so the row is as wide as it is on the page.
  template: `<div style="padding: 24px">
    <fd-board-row [issue]="item().issue">
      <span rowExplanation>{{ item().explanation }}</span>
      <fd-row-action rowAction [item]="item()" />
    </fd-board-row>
  </div>`,
})
class HostComponent {
  readonly item = signal(failedItem('timeout'));
}

function render(classification = 'timeout', retryError: string | null = null): HTMLElement {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      {
        provide: WorkerSignalRService,
        useValue: { activeAgentCount: signal(0), agentActivityForIssue: () => null },
      },
      { provide: IssueService, useValue: { retryIssue: () => of(retryError) } },
    ],
  });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentInstance.item.set(failedItem(classification));
  fixture.detectChanges();
  if (retryError !== null) {
    fixture.nativeElement.querySelector('.row-action__btn').click();
    fixture.detectChanges();
  }
  return fixture.nativeElement as HTMLElement;
}

function box(el: HTMLElement, selector: string): DOMRect {
  return el.querySelector<HTMLElement>(selector)!.getBoundingClientRect();
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('row action layout', () => {
  // Restores the runner's viewport, so later layout specs measure as before.
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it.each([760, 1280])(
    'sits under the marker on line 2 at %ipx, above the title overlay',
    async (width) => {
      // Arrange
      await page.viewport(width, 800);

      // Act
      const el = render();

      // Assert
      const marker = box(el, '.board-row__marker');
      const title = box(el, '.board-row__title');
      const button = box(el, '.row-action__btn');
      expect(button.height).toBeGreaterThanOrEqual(32);
      expect(button.top).toBeGreaterThanOrEqual(title.bottom);
      expect(button.left).toBeGreaterThanOrEqual(marker.left - 1);
      expect(Math.abs(button.right - marker.right)).toBeLessThanOrEqual(1);
      const hit = document.elementFromPoint(
        button.left + button.width / 2,
        button.top + button.height / 2,
      );
      expect(hit?.closest('.row-action__btn')).not.toBeNull();
      expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
    },
  );

  it.each([320, 759])('stays inside the row on line 2 at %ipx', async (width) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render(
      'a_failure_category_name_long_enough_to_wrap_the_explanation_onto_several_lines',
    );

    // Assert
    const row = box(el, '.board-row');
    const title = box(el, '.board-row__title');
    const button = box(el, '.row-action__btn');
    expect(button.top).toBeGreaterThanOrEqual(title.bottom);
    expect(button.right).toBeLessThanOrEqual(row.right);
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
  });

  it("shows the action's error in full under the bar, never truncated", async () => {
    // Arrange
    await page.viewport(1280, 800);
    const message = 'Failed to retry issue because the provider refused the request twice.';

    // Act
    const el = render('timeout', message);

    // Assert
    const bar = box(el, '.board-row__bar');
    const error = el.querySelector<HTMLElement>('.row-action__error')!;
    const errorBox = error.getBoundingClientRect();
    expect(error.getAttribute('role')).toBe('alert');
    expect(Math.abs(errorBox.right - bar.right)).toBeLessThanOrEqual(1);
    expect(errorBox.left).toBeGreaterThanOrEqual(bar.left - 1);
    expect(error.scrollWidth).toBeLessThanOrEqual(error.clientWidth);
  });
});
