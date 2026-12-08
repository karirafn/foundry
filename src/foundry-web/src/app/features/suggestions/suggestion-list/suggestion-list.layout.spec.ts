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
    'caps a row at 72rem and right-aligns the gauge column at 1440px under %s',
    async (view) => {
      // Arrange
      await page.viewport(1440, 900);

      // Act
      const el = render(1440, view);

      // Assert
      const rem = parseFloat(getComputedStyle(document.documentElement).fontSize);
      const row = el.querySelector<HTMLElement>('.suggestion-row')!;
      const box = row.getBoundingClientRect();
      const gauges = row.querySelector('.suggestion-row__gauges')!.getBoundingClientRect();
      const title = row.querySelector('.suggestion-row__title')!.getBoundingClientRect();
      expect(box.width).toBeLessThanOrEqual(72 * rem + 0.5);
      expect(box.right - gauges.right).toBeLessThanOrEqual(
        parseFloat(getComputedStyle(row).paddingRight) + 1,
      );
      expect(gauges.left).toBeGreaterThan(title.right - 1);
    },
  );

  it.each(['pending', 'all'] as const)(
    'puts the gauges below the meta line at 390px under %s without overflow',
    async (view) => {
      // Arrange
      await page.viewport(390, 800);

      // Act
      const el = render(390, view);

      // Assert
      const row = el.querySelector<HTMLElement>('.suggestion-row')!;
      const meta = row.querySelector('.suggestion-row__meta')!.getBoundingClientRect();
      const gauges = row.querySelector('.suggestion-row__gauges')!.getBoundingClientRect();
      expect(gauges.top).toBeGreaterThanOrEqual(meta.bottom);
      expect(row.scrollWidth).toBeLessThanOrEqual(row.clientWidth);
    },
  );
});
