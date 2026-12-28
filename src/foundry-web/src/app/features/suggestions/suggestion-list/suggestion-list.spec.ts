import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { SuggestionListComponent, SuggestionOpenRequest } from './suggestion-list';
import { SuggestionListItem } from '../suggestion.model';
import { buildItem, buildVersion } from '../testing/suggestion.fixture';

@Component({
  imports: [SuggestionListComponent],
  template: `<fd-suggestion-list
    [items]="items()"
    [view]="view()"
    [showStateReason]="showReason()"
    [selectedId]="selectedId()"
    (open)="opened.push($event)"
    (changed)="changed.push($event)"
  />`,
})
class HostComponent {
  readonly items = signal<SuggestionListItem[]>([]);
  readonly showReason = signal(false);
  readonly view = signal<'pending' | 'all'>('all');
  readonly selectedId = signal<string | null>(null);
  readonly opened: SuggestionOpenRequest[] = [];
  readonly changed: SuggestionListItem[] = [];
}

async function render(
  items: SuggestionListItem[],
  showReason = false,
  view: 'pending' | 'all' = 'all',
) {
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentInstance.items.set(items);
  fixture.componentInstance.showReason.set(showReason);
  fixture.componentInstance.view.set(view);
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement, host: fixture.componentInstance };
}

describe('SuggestionListComponent', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  });

  it('renders the rows in the order given, without re-sorting', async () => {
    // Arrange
    const items = [
      buildItem({ id: 'a', title: 'Low benefit first', benefit: 1 }),
      buildItem({ id: 'b', title: 'High benefit second', benefit: 5 }),
    ];

    // Act
    const { el } = await render(items);

    // Assert
    const titles = Array.from(el.querySelectorAll('.suggestion-row__title')).map((t) =>
      t.textContent?.trim(),
    );
    expect(titles).toEqual(['Low benefit first', 'High benefit second']);
  });

  it('shows the title, target, type, sightings and state of a row', async () => {
    // Act
    const { el } = await render([
      buildItem({ targetName: 'acme/api', sightings: 3, state: 'issue_created' }),
    ]);

    // Assert
    const text = el.querySelector('.suggestion-row')!.textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('Cache the provider rate budget');
    expect(text).toContain('Rate budget reads hit the provider on every poll.');
    expect(text).toContain('Refactor');
    expect(text).toContain('Seen 3×');
    expect(text).toContain('Issue created');
  });

  it('marks a suggestion seen once and a re-raised one', async () => {
    // Act
    const { el } = await render([buildItem({ sightings: 1, reRaised: true })]);

    // Assert
    expect(el.querySelector('.suggestion-row__seen')?.textContent?.trim()).toBe('Seen once');
    expect(el.querySelector('.suggestion-row__tag--once')).toBeNull();
    expect(el.querySelector('.suggestion-row__tag--reraised')?.textContent?.trim()).toBe(
      'Re-raised',
    );
  });

  it('shows the state reason only when asked', async () => {
    // Act
    const hidden = await render([
      buildItem({ state: 'stale', stateReason: 'No sighting in 90 days' }),
    ]);
    TestBed.resetTestingModule();
    const shown = await render(
      [buildItem({ state: 'stale', stateReason: 'No sighting in 90 days' })],
      true,
    );

    // Assert
    expect(hidden.el.querySelector('.suggestion-row__reason')).toBeNull();
    expect(shown.el.querySelector('.suggestion-row__reason')?.textContent?.trim()).toBe(
      'No sighting in 90 days',
    );
  });

  it('renders model text as text, never as markup', async () => {
    // Act
    const { el } = await render([buildItem({ title: '<img src=x onerror=alert(1)>Title' })]);

    // Assert
    expect(el.querySelector('img')).toBeNull();
    expect(el.querySelector('.suggestion-row__title')?.textContent?.trim()).toBe(
      '<img src=x onerror=alert(1)>Title',
    );
  });

  it('emits the id and the row button when a row is activated', async () => {
    // Arrange
    const { el, host } = await render([buildItem({ id: 'a' })]);
    const button = el.querySelector<HTMLButtonElement>('button.suggestion-row')!;

    // Act
    button.click();

    // Assert
    expect(button.type).toBe('button');
    expect(host.opened).toEqual([{ id: 'a', invoker: button }]);
  });

  it('marks the selected row as current', async () => {
    // Arrange
    const { fixture, el, host } = await render([buildItem({ id: 'a' }), buildItem({ id: 'b' })]);

    // Act
    host.selectedId.set('b');
    await fixture.whenStable();

    // Assert
    const current = Array.from(el.querySelectorAll('button[aria-current="true"]'));
    expect(current).toHaveLength(1);
    expect(current[0].closest('[data-suggestion-id]')?.getAttribute('data-suggestion-id')).toBe(
      'b',
    );
  });

  it('renders the lead row only under Pending, with its reason', async () => {
    // Arrange
    const items = [
      buildItem({ id: 'a', benefit: 5 }),
      buildItem({ id: 'b', benefit: 3 }),
    ];

    // Act
    const pending = await render(items, false, 'pending');
    TestBed.resetTestingModule();
    const all = await render(items, false, 'all');

    // Assert
    const lead = pending.el.querySelectorAll('.suggestion-row--lead');
    expect(lead).toHaveLength(1);
    expect(lead[0].closest('[data-suggestion-id]')?.getAttribute('data-suggestion-id')).toBe('a');
    expect(lead[0].querySelector('.suggestion-row__lead-label')?.textContent?.trim()).toBe('Up next');
    expect(lead[0].querySelector('.suggestion-row__lead-reason')?.textContent?.trim()).toBe(
      'Highest benefit (5/5)',
    );
    expect(lead[0].querySelector('.suggestion-row__meter')?.getAttribute('aria-label')).toBe(
      'Benefit 5 of 5',
    );
    expect(all.el.querySelector('.suggestion-row--lead')).toBeNull();
  });

  it('shows no reason on the lead row of a single item', async () => {
    // Act
    const { el } = await render([buildItem({ id: 'a' })], false, 'pending');

    // Assert
    expect(el.querySelector('.suggestion-row__lead-label')?.textContent?.trim()).toBe('Up next');
    expect(el.querySelector('.suggestion-row__lead-reason')).toBeNull();
  });

  it('hides the state tag under Pending and shows it under All', async () => {
    // Arrange
    const items = [buildItem({ state: 'merged' })];

    // Act
    const pending = await render(items, false, 'pending');
    TestBed.resetTestingModule();
    const all = await render(items, false, 'all');

    // Assert
    expect(pending.el.querySelector('.suggestion-row__tag--state')).toBeNull();
    const tag = all.el.querySelector('.suggestion-row__tag--state')!;
    expect(tag.textContent?.trim()).toBe('Merged');
    expect(tag.getAttribute('data-state')).toBe('merged');
  });

  it('names the benefit meter and the effort chip for assistive technology', async () => {
    // Act
    const { el } = await render([buildItem({ benefit: 4, effort: 'L' })]);

    // Assert
    const meter = el.querySelector('[role="img"]')!;
    expect(meter.getAttribute('aria-label')).toBe('Benefit 4 of 5');
    expect(meter.querySelectorAll('.suggestion-row__segment--filled')).toHaveLength(4);
    const chip = el.querySelector('.suggestion-row__chip')!;
    expect(chip.getAttribute('aria-label')).toBe('Effort large');
    expect(chip.textContent?.trim()).toBe('L');
  });

  it('labels both gauges on every row, with no number beside the meter', async () => {
    // Act
    const { el } = await render([buildItem({ id: 'a' }), buildItem({ id: 'b', benefit: 2 })], false, 'pending');

    // Assert
    for (const row of Array.from(el.querySelectorAll('.suggestion-row'))) {
      const captions = Array.from(row.querySelectorAll('.suggestion-row__caption')).map((c) =>
        c.textContent?.trim(),
      );
      expect(captions).toEqual(['Benefit', 'Effort']);
    }
  });

  it('shows the last segment of the slug with the full slug as title, and Foundry whole', async () => {
    // Act
    const { el } = await render([
      buildItem({ id: 'a', targetName: 'acme/api' }),
      buildItem({ id: 'b', targetName: 'Foundry' }),
      buildItem({ id: 'c', targetName: 'unknown repository' }),
    ]);

    // Assert
    const targets = Array.from(el.querySelectorAll<HTMLElement>('.suggestion-row__target'));
    expect(targets.map((t) => t.textContent?.trim())).toEqual(['api', 'Foundry', 'unknown repository']);
    expect(targets.map((t) => t.title)).toEqual(['acme/api', 'Foundry', 'unknown repository']);
  });

  describe('origin', () => {
    afterEach(() => vi.useRealTimers());

    it.each([
      [{ role: 'retrospective', at: '2026-12-03T12:00:00Z', workerRunId: null, issueNumber: null }, 'Audit · Dec 3'],
      [{ role: 'postmortem', at: '2026-12-04T12:00:00Z', workerRunId: null, issueNumber: 1519 }, 'Post-mortem #1519 · Dec 4'],
      [{ role: 'postmortem', at: '2026-12-04T12:00:00Z', workerRunId: null, issueNumber: null }, 'Post-mortem · Dec 4'],
      [{ role: 'retrospective', at: '2025-03-02T12:00:00Z', workerRunId: null, issueNumber: null }, 'Audit · Mar 2, 2025'],
    ] as const)('reads %j as "%s"', async (origin, expected) => {
      // Arrange
      vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-08T12:00:00Z') });

      // Act
      const { el } = await render([buildItem({ origin: { ...origin } })]);

      // Assert
      expect(el.querySelector('.suggestion-row__origin')?.textContent?.trim()).toBe(expected);
    });
  });

  it('clamps the summary to two lines', async () => {
    // Act
    const { el } = await render([buildItem({ summary: 'word '.repeat(200) })]);

    // Assert
    const summary = el.querySelector<HTMLElement>('.suggestion-row__summary')!;
    expect(getComputedStyle(summary).overflow).toBe('hidden');
  });

  describe('vetting', () => {
    function textOf(node: Element | null | undefined): string {
      return (node?.textContent ?? '').replace(/\s+/g, ' ').trim();
    }

    const reworked = (): SuggestionListItem =>
      buildItem({
        title: 'Third title',
        versions: [
          buildVersion({ round: 0, title: 'First title' }),
          buildVersion({
            round: 1,
            title: 'Second title',
            vetterReason: 'The premise was half right.',
            vettingRunId: 'vet-1',
          }),
          buildVersion({
            round: 2,
            title: 'Third title',
            vetterReason: 'The target was wrong.',
            vettingRunId: 'vet-2',
          }),
        ],
      });

    it('shows a vetting suggestion under a Vetting chip', async () => {
      // Act
      const { el } = await render([buildItem({ state: 'vetting' })]);

      // Assert
      const chip = el.querySelector('.suggestion-row__tag--state')!;
      expect(textOf(chip)).toBe('Vetting');
      expect(chip.getAttribute('data-state')).toBe('vetting');
    });

    it('shows an unknown state as its raw token', async () => {
      // Act
      const { el } = await render([buildItem({ state: 'on_hold' as SuggestionListItem['state'] })]);

      // Assert
      expect(textOf(el.querySelector('.suggestion-row__tag--state'))).toBe('on_hold');
    });

    it('shows a failed vetting with its reason and a Retry action', async () => {
      // Act
      const { el } = await render([
        buildItem({ state: 'vetting', vettingFailure: 'usage_limit: the run ran out of budget' }),
      ]);

      // Assert
      const failure = el.querySelector('.suggestion-vetting__failure')!;
      expect(textOf(failure)).toContain('Vetting failed');
      expect(textOf(failure)).toContain('usage_limit: the run ran out of budget');
      expect(failure.querySelector('button')?.textContent?.trim()).toBe('Retry');
    });

    it('shows no failure while vetting has not failed', async () => {
      // Act
      const { el } = await render([buildItem({ state: 'vetting' })]);

      // Assert
      expect(el.querySelector('.suggestion-vetting__failure')).toBeNull();
    });

    it('retries the vetting and reports the suggestion the server returns', async () => {
      // Arrange
      const { fixture, el, host } = await render([
        buildItem({ state: 'vetting', vettingFailure: 'crash: exit 1' }),
      ]);
      const http = TestBed.inject(HttpTestingController);

      // Act
      el.querySelector<HTMLButtonElement>('.suggestion-vetting__failure button')!.click();
      const req = http.expectOne('/api/suggestions/s-1/vetting/retry');
      req.flush(buildItem({ state: 'vetting', vettingFailure: null }));
      await fixture.whenStable();

      // Assert
      expect(req.request.method).toBe('POST');
      expect(host.changed.map((i) => i.vettingFailure)).toEqual([null]);
    });

    it('says why a retry failed and keeps the Retry action', async () => {
      // Arrange
      const { fixture, el } = await render([
        buildItem({ state: 'vetting', vettingFailure: 'crash: exit 1' }),
      ]);
      const http = TestBed.inject(HttpTestingController);

      // Act
      el.querySelector<HTMLButtonElement>('.suggestion-vetting__failure button')!.click();
      http
        .expectOne('/api/suggestions/s-1/vetting/retry')
        .flush(
          { detail: 'The suggestion is not in vetting.' },
          { status: 409, statusText: 'Conflict' },
        );
      await fixture.whenStable();

      // Assert
      const failure = el.querySelector('.suggestion-vetting__failure')!;
      expect(textOf(failure)).toContain('The suggestion is not in vetting.');
      expect(failure.querySelector<HTMLButtonElement>('button')!.disabled).toBe(false);
    });

    it('labels a reworked suggestion with its rework count', async () => {
      // Act
      const { el } = await render([reworked()]);

      // Assert
      expect(textOf(el.querySelector('.suggestion-row__title'))).toBe('Third title');
      expect(textOf(el.querySelector('.suggestion-row__tag--reworked'))).toBe('Reworked 2×');
    });

    it('shows no rework label or disclosure for a single version', async () => {
      // Act
      const { el } = await render([buildItem({ state: 'vetting' })]);

      // Assert
      expect(el.querySelector('.suggestion-row__tag--reworked')).toBeNull();
      expect(el.querySelector('.suggestion-vetting__versions')).toBeNull();
    });

    it('lists each earlier version with the reason it was reworked and that run', async () => {
      // Act
      const { el } = await render([reworked()]);

      // Assert
      const disclosure = el.querySelector<HTMLDetailsElement>('details.suggestion-vetting__versions')!;
      expect(disclosure.open).toBe(false);
      expect(textOf(disclosure.querySelector('summary'))).toBe('Earlier versions (2)');
      const versions = Array.from(disclosure.querySelectorAll('.suggestion-vetting__version'));
      expect(versions.map((v) => textOf(v.querySelector('.suggestion-vetting__version-title')))).toEqual([
        'First title',
        'Second title',
      ]);
      expect(versions.map((v) => textOf(v.querySelector('.suggestion-vetting__version-reason')))).toEqual([
        'Reworked: The premise was half right.',
        'Reworked: The target was wrong.',
      ]);
      expect(versions.map((v) => textOf(v.querySelector('.transcript-link')))).toEqual([
        'Vetting transcript',
        'Vetting transcript',
      ]);
    });

    it('shows a vetter\'s dismissal reason with a link to its run', async () => {
      // Act
      const { el } = await render([
        buildItem({
          state: 'dismissed',
          stateReason: 'The premise is false.',
          stateWorkerRunId: 'vet-3',
        }),
      ]);

      // Assert
      const dismissal = el.querySelector('.suggestion-vetting__dismissal')!;
      expect(textOf(dismissal)).toContain('Dismissed by vetting: The premise is false.');
      expect(textOf(dismissal.querySelector('.transcript-link'))).toBe('Vetting transcript');
    });

    it('links no run for a person\'s dismissal', async () => {
      // Act
      const { el } = await render([
        buildItem({ state: 'dismissed', stateReason: 'Not wanted', stateWorkerRunId: null }),
      ]);

      // Assert
      expect(el.querySelector('.suggestion-vetting__dismissal')).toBeNull();
      expect(el.querySelector('.transcript-link')).toBeNull();
    });
  });
});
