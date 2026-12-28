import { CUSTOM_ELEMENTS_SCHEMA, Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { page } from 'vitest/browser';
import { describe, expect, it } from 'vitest';
import { ClassificationGroupComponent } from './classification-group';
import { MergeRequestGroupComponent } from './merge-request-group';
import { RelationsGroupComponent } from './relations-group';
import { SpendGroupComponent } from './spend-group';
import { BUCKETS, SUMMARY, detailWith, summaryWith, timelineWith } from './side-column.fixture';

@Component({
  selector: 'fd-side-column-layout-host',
  schemas: [CUSTOM_ELEMENTS_SCHEMA],
  imports: [MergeRequestGroupComponent, SpendGroupComponent, ClassificationGroupComponent, RelationsGroupComponent],
  styleUrl: '../issue-page.scss',
  template: `<div class="issue-page__body">
    <fd-merge-request-group class="issue-page__pr" [detail]="detail" [summary]="summary" />
    <fd-spend-group class="issue-page__spend" [summary]="summary" [timeline]="timeline" />
    <fd-issue-timeline style="height: 600px">Timeline</fd-issue-timeline>
    <fd-classification-group class="issue-page__classification" [detail]="detail" />
    <fd-relations-group class="issue-page__relations" [detail]="detail" [summary]="summary" [knownIssues]="[]" />
  </div>`,
})
class HostComponent {
  readonly detail = detailWith({ labels: ['foundry'], stateDetails: { branchName: 'feat/1-x', blockedBy: [{ issueNumber: 9, reason: null }] } });
  readonly summary = summaryWith({ ...SUMMARY, pullRequestUrl: 'https://github.com/acme/api/pull/9' });
  readonly timeline = timelineWith(BUCKETS);
}

async function render(width: number): Promise<HTMLElement> {
  await page.viewport(width, 900);
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(HostComponent);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

const top = (el: HTMLElement, selector: string): number => el.querySelector(selector)!.getBoundingClientRect().top;
const left = (el: HTMLElement, selector: string): number => el.querySelector(selector)!.getBoundingClientRect().left;

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('issue page side column layout', () => {
  it('puts Merge request and Spend above the Timeline and Classification and Relations below it under 900px', async () => {
    // Act
    const el = await render(700);

    // Assert
    expect(top(el, 'fd-merge-request-group')).toBeLessThan(top(el, 'fd-spend-group'));
    expect(top(el, 'fd-spend-group')).toBeLessThan(top(el, 'fd-issue-timeline'));
    expect(top(el, 'fd-issue-timeline')).toBeLessThan(top(el, 'fd-classification-group'));
    expect(top(el, 'fd-classification-group')).toBeLessThan(top(el, 'fd-relations-group'));
  });

  it('stacks the four groups in a second column beside the Timeline from 900px', async () => {
    // Act
    const el = await render(1200);

    // Assert
    const column = left(el, 'fd-merge-request-group');
    expect(column).toBeGreaterThan(left(el, 'fd-issue-timeline'));
    for (const group of ['fd-spend-group', 'fd-classification-group', 'fd-relations-group']) {
      expect(left(el, group)).toBe(column);
    }
    expect(top(el, 'fd-merge-request-group')).toBeLessThan(top(el, 'fd-spend-group'));
    expect(top(el, 'fd-spend-group')).toBeLessThan(top(el, 'fd-classification-group'));
    expect(top(el, 'fd-classification-group')).toBeLessThan(top(el, 'fd-relations-group'));
  });

  it('ends a group one spacing step above the next group\'s heading, with no extra space under its rows', async () => {
    // Act
    const el = await render(1200);

    // Assert
    const rowsBottom = el.querySelector('fd-merge-request-group .side-group__list')!.getBoundingClientRect().bottom;
    const spacing = parseFloat(getComputedStyle(el).getPropertyValue('--fd-spacing-xl')) * 16;
    expect(top(el, 'fd-spend-group h2') - rowsBottom).toBe(spacing);
  });

  it('leaves one spacing step between the Timeline and Classification under 900px', async () => {
    // Act
    const el = await render(700);

    // Assert
    const timelineBottom = el.querySelector('fd-issue-timeline')!.getBoundingClientRect().bottom;
    const spacing = parseFloat(getComputedStyle(el).getPropertyValue('--fd-spacing-xl')) * 16;
    expect(top(el, 'fd-classification-group h2') - timelineBottom).toBe(spacing);
  });
});
