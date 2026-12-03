import { Component, input } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { page } from 'vitest/browser';
import { buildItem } from '../testing/suggestion.fixture';
import { SuggestionListComponent } from './suggestion-list';

@Component({
  selector: 'fd-suggestion-list-layout-host',
  imports: [SuggestionListComponent],
  template: `<div [style.width.px]="width()" style="padding: 0">
    <fd-suggestion-list [items]="items" [view]="view()" />
  </div>`,
})
class HostComponent {
  readonly width = input.required<number>();
  readonly view = input<'pending' | 'all'>('all');
  readonly items = [
    buildItem({
      id: 'a',
      title: `Reduce ${'Supercalifragilistic'.repeat(4)} retries`,
      targetName: 'acme/a-very-long-repository-name-for-layout',
      reRaised: true,
      effort: 'L',
    }),
    buildItem({ id: 'b' }),
  ];
}

function render(width: number, view: 'pending' | 'all'): HTMLElement {
  TestBed.resetTestingModule();
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentRef.setInput('width', width);
  fixture.componentRef.setInput('view', view);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('suggestion list layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it.each(['pending', 'all'] as const)(
    'puts the meter and chip below the title at 360px under %s without overflow',
    async (view) => {
      // Arrange
      await page.viewport(360, 800);

      // Act
      const el = render(360, view);

      // Assert
      const row = el.querySelector<HTMLElement>('.suggestion-row')!;
      const title = row.querySelector('.suggestion-row__title')!.getBoundingClientRect();
      const meter = row.querySelector('.suggestion-row__meter')!.getBoundingClientRect();
      const chip = row.querySelector('.suggestion-row__chip')!.getBoundingClientRect();
      expect(meter.top).toBeGreaterThanOrEqual(title.bottom);
      expect(chip.top).toBeGreaterThanOrEqual(title.bottom);
      expect(row.scrollWidth).toBeLessThanOrEqual(row.clientWidth);
    },
  );
});
