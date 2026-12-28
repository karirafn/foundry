import { Component, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ClassificationGroupComponent } from './classification-group';
import { MergeRequestGroupComponent } from './merge-request-group';
import { RelationsGroupComponent } from './relations-group';
import { SpendGroupComponent } from './spend-group';
import { BUCKETS, FRESH_DETAIL, SUMMARY, detailWith, summaryWith, timelineWith } from './side-column.fixture';

@Component({
  imports: [MergeRequestGroupComponent, SpendGroupComponent, ClassificationGroupComponent, RelationsGroupComponent],
  template: `
    <fd-merge-request-group [detail]="detail" [summary]="summary" />
    <fd-spend-group [summary]="summary" [timeline]="timeline" />
    <fd-classification-group [detail]="detail" />
    <fd-relations-group [detail]="detail" [summary]="summary" [knownIssues]="[]" />
  `,
})
class HostComponent {
  detail = FRESH_DETAIL;
  summary = SUMMARY;
  timeline = timelineWith(null) as ReturnType<typeof timelineWith> | null;
}

async function render(init: (host: HostComponent) => void): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideZonelessChangeDetection(), provideRouter([])] });
  const fixture = TestBed.createComponent(HostComponent);
  init(fixture.componentInstance);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('side column groups', () => {
  it('renders no group heading for a fresh issue with no rows', async () => {
    // Act
    const el = await render((h) => (h.timeline = null));

    // Assert
    expect(el.querySelectorAll('h2')).toHaveLength(0);
  });

  it('titles the merge request group with the provider term', async () => {
    // Act
    const el = await render((h) => {
      h.summary = summaryWith({ providerType: 'gitlab', pullRequestUrl: 'https://gitlab.com/a/b/-/merge_requests/1' });
    });

    // Assert
    expect(el.querySelector('fd-merge-request-group h2')?.textContent).toBe('Merge request');
    expect(el.querySelector('fd-merge-request-group a')?.textContent?.trim()).toBe('View merge request');
  });

  it('uses neutral terms for an unknown provider', async () => {
    // Act
    const el = await render((h) => {
      h.summary = summaryWith({ providerType: 'forgejo', pullRequestUrl: 'https://forge.example/a/b/pulls/1' });
    });

    // Assert
    expect(el.querySelector('fd-merge-request-group h2')?.textContent).toBe('Pull request');
  });

  it('draws the bar with an accessible label, a dotted Waiting segment and the downtime note', async () => {
    // Act
    const el = await render((h) => (h.timeline = timelineWith({ ...BUCKETS, downtimeExcludedMs: 3_600_000 })));

    // Assert
    const bar = el.querySelector('fd-spend-group [role="img"]');
    expect(bar?.getAttribute('aria-label')).toContain('Where the time went: Claude working 57m 0s');
    expect(bar?.querySelectorAll('i')).toHaveLength(4);
    expect(bar?.querySelector('.side-group__tone--waiting')).not.toBeNull();
    expect(el.querySelectorAll('fd-spend-group .side-group__time li')).toHaveLength(4);
    expect(el.querySelector('fd-spend-group .side-group__downtime')?.textContent).toBe('plus 1h 0m while Foundry was off');
  });

  it('hides the bar and the note while the timeline has no buckets', async () => {
    // Act
    const el = await render((h) => (h.timeline = timelineWith(null)));

    // Assert
    expect(el.querySelector('fd-spend-group [role="img"]')).toBeNull();
    expect(el.querySelector('fd-spend-group .side-group__downtime')).toBeNull();
  });

  describe('across the clock tick', () => {
    afterEach(() => {
      vi.useRealTimers();
    });

    it('advances the wall time of an open round without buckets', () => {
      // Arrange
      vi.useFakeTimers({ now: Date.parse('2026-01-01T05:00:00Z') });
      TestBed.configureTestingModule({ providers: [provideZonelessChangeDetection(), provideRouter([])] });
      const fixture = TestBed.createComponent(HostComponent);
      fixture.componentInstance.timeline = timelineWith(null);
      fixture.detectChanges();
      const wall = (): string | undefined =>
        (fixture.nativeElement as HTMLElement).querySelector('fd-spend-group dd')?.textContent?.trim();
      expect(wall()).toBe('5h 0m');

      // Act
      vi.advanceTimersByTime(60_000);
      fixture.detectChanges();

      // Assert
      expect(wall()).toBe('5h 1m');
    });
  });

  it('shows classification and relations rows with their links', async () => {
    // Act
    const el = await render((h) => {
      h.detail = detailWith({ labels: ['foundry'], stateDetails: { blockedBy: [{ issueNumber: 9, reason: null }] } });
    });

    // Assert
    expect(el.querySelector('fd-classification-group .side-group__pill')?.textContent).toBe('foundry');
    expect(el.querySelector('fd-relations-group a')?.getAttribute('href')).toBe('https://github.com/acme/api/issues/9');
  });
});
