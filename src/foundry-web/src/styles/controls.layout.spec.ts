import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';

@Component({
  selector: 'fd-controls-layout-host',
  styleUrl: './controls.layout.spec.scss',
  template: `<button class="normal">Normal</button>
    <button class="primary">Primary</button>
    <button class="danger">Danger</button>
    <button class="quiet">Quiet</button>
    <button class="icon" aria-label="Icon">×</button>
    <button class="normal" disabled>Disabled</button>
    <button class="primary" disabled>Disabled primary</button>`,
})
class HostComponent {}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('action button set', () => {
  function buttons(): HTMLButtonElement[] {
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    return Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button'));
  }

  it('gives every kind a 32px height with a fine pointer', () => {
    for (const button of buttons()) {
      if (matchMedia('(any-pointer: coarse)').matches) {
        expect(button.getBoundingClientRect().height).toBe(44);
      } else {
        expect(button.getBoundingClientRect().height).toBe(32);
      }
    }
  });

  it('gives the icon button a square box', () => {
    const rect = buttons()[4].getBoundingClientRect();
    expect(rect.width).toBe(rect.height);
  });

  it('shares 13px text and the page font across every kind', () => {
    const all = buttons();
    for (const button of all) {
      const style = getComputedStyle(button);
      expect(style.fontSize).toBe('13px');
      expect(style.fontFamily).toBe(getComputedStyle(all[0]).fontFamily);
    }
    expect(getComputedStyle(all[0]).fontFamily).toBe(getComputedStyle(document.body).fontFamily);
  });

  it('shows a disabled button of any kind the same way', () => {
    const [, , , , , disabled, disabledPrimary] = buttons();
    for (const button of [disabled, disabledPrimary]) {
      const style = getComputedStyle(button);
      expect(style.opacity).toBe('1');
      expect(style.backgroundColor).toBe(getComputedStyle(disabled).backgroundColor);
      expect(style.borderTopColor).toBe(getComputedStyle(disabled).borderTopColor);
      expect(style.color).toBe(getComputedStyle(disabled).color);
    }
  });
});
