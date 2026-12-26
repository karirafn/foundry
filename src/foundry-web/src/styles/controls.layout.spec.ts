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
    <button class="primary" disabled>Disabled primary</button>
    <button class="danger" disabled>Disabled danger</button>
    <button class="quiet" aria-disabled="true">Aria-disabled quiet</button>
    <button class="primary" aria-disabled="true">Aria-disabled primary</button>
    <button class="icon" aria-disabled="true" aria-label="Aria-disabled icon">×</button>`,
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

  function tokenColour(token: string): string {
    const probe = document.createElement('span');
    probe.style.color = `var(${token})`;
    document.body.appendChild(probe);
    const colour = getComputedStyle(probe).color;
    probe.remove();
    return colour;
  }

  it('shows a disabled or aria-disabled button of any kind in the disabled tokens at full opacity', () => {
    const disabled = buttons().filter((b) => b.disabled || b.getAttribute('aria-disabled') === 'true');
    expect(disabled.length).toBe(6);
    const background = tokenColour('--fd-border-muted');
    const border = tokenColour('--fd-border-default');
    const text = tokenColour('--fd-text-secondary');
    for (const button of disabled) {
      const style = getComputedStyle(button);
      expect(style.opacity, button.textContent ?? '').toBe('1');
      expect(style.backgroundColor, button.textContent ?? '').toBe(background);
      expect(style.borderTopColor, button.textContent ?? '').toBe(border);
      expect(style.color, button.textContent ?? '').toBe(text);
    }
  });
});
