import { TestBed } from '@angular/core/testing';
import { page } from 'vitest/browser';
import { StartedBarComponent } from './started-bar';

function render(needs: number, started: number, queue: number): HTMLElement {
  const fixture = TestBed.createComponent(StartedBarComponent);
  const host = fixture.nativeElement as HTMLElement;
  host.style.display = 'block';
  host.style.padding = '16px';
  document.body.appendChild(host);
  fixture.componentRef.setInput('needs', needs);
  fixture.componentRef.setInput('started', started);
  fixture.componentRef.setInput('queue', queue);
  fixture.detectChanges();
  return host;
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('started bar layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => {
    document.body.innerHTML = '';
    await page.viewport(original.width, original.height);
  });

  for (const width of [1440, 390]) {
    it(`keeps the bar and its text on one line without overflow at ${width}px`, async () => {
      await page.viewport(width, 800);

      const el = render(2, 3, 7);

      const track = el.querySelector('.started-bar__track')!.getBoundingClientRect();
      const text = el.querySelector('.started-bar__text')!.getBoundingClientRect();
      expect(track.height).toBe(10);
      expect(text.left).toBeGreaterThanOrEqual(track.right);
      expect(Math.abs(text.top + text.height / 2 - (track.top + track.height / 2))).toBeLessThanOrEqual(1);
      expect(text.height).toBeLessThan(24);
      expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
    });
  }

  it('keeps one needs-you issue in 90 at least 4px wide', async () => {
    await page.viewport(390, 800);

    const el = render(1, 19, 70);

    const needs = el.querySelector('.started-bar__segment--needs')!.getBoundingClientRect();
    expect(needs.width).toBeGreaterThanOrEqual(4);
  });
});
