import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { SuggestionListComponent, SuggestionOpenRequest } from './suggestion-list';
import { SuggestionListItem } from '../suggestion.model';
import { buildItem } from '../testing/suggestion.fixture';

@Component({
  imports: [SuggestionListComponent],
  template: `<fd-suggestion-list
    [items]="items()"
    [showStateReason]="showReason()"
    [selectedId]="selectedId()"
    (open)="opened.push($event)"
  />`,
})
class HostComponent {
  readonly items = signal<SuggestionListItem[]>([]);
  readonly showReason = signal(false);
  readonly selectedId = signal<string | null>(null);
  readonly opened: SuggestionOpenRequest[] = [];
}

async function render(items: SuggestionListItem[], showReason = false) {
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentInstance.items.set(items);
  fixture.componentInstance.showReason.set(showReason);
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement, host: fixture.componentInstance };
}

describe('SuggestionListComponent', () => {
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

  it('shows the title, target, type, benefit, effort, sightings and state of a row', async () => {
    // Act
    const { el } = await render([
      buildItem({ targetName: 'acme/api', sightings: 3, state: 'issue_created' }),
    ]);

    // Assert
    const text = el.querySelector('.suggestion-row')!.textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('Cache the provider rate budget');
    expect(text).toContain('acme/api');
    expect(text).toContain('Refactor');
    expect(text).toContain('Benefit 4/5');
    expect(text).toContain('Effort M');
    expect(text).toContain('3 sightings');
    expect(text).toContain('Issue created');
  });

  it('marks a suggestion seen once and a re-raised one', async () => {
    // Act
    const { el } = await render([buildItem({ sightings: 1, reRaised: true })]);

    // Assert
    expect(el.querySelector('.suggestion-row__tag--once')?.textContent?.trim()).toBe('Seen once');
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
});
