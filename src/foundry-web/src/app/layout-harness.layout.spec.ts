import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';

@Component({
  selector: 'fd-layout-harness',
  template: '<p>layout harness</p>',
})
class LayoutHarnessComponent {}

// jsdom performs no layout and applies no global stylesheet, so this only passes in the
// browser run of the test-layout target, where src/styles.scss is loaded.
// test-layout also loads src/testing/layout-font.css, which pins --fd-font-family and
// --fd-font-mono to the bundled 'FdLayoutTest' font, so text widths are the same in the
// worker image's Chromium and in CI's Playwright Chromium. Layout specs rely on this pinned font.
describe('layout harness', () => {
  it('applies the global stylesheet to rendered components', async () => {
    const fixture = TestBed.createComponent(LayoutHarnessComponent);
    await fixture.whenStable();

    const root = fixture.nativeElement as HTMLElement;

    expect(getComputedStyle(root).boxSizing).toBe('border-box');
  });

  it('pins both font variables to the bundled test font', async () => {
    const style = getComputedStyle(document.documentElement);

    expect(style.getPropertyValue('--fd-font-family').trim()).toMatch(/^["']FdLayoutTest["']$/);
    expect(style.getPropertyValue('--fd-font-mono').trim()).toMatch(/^["']FdLayoutTest["']$/);

    await document.fonts.load('16px FdLayoutTest');

    expect(document.fonts.check('16px FdLayoutTest')).toBe(true);
  });

  it('measures one string the same width in sans and mono text', async () => {
    await document.fonts.load('16px FdLayoutTest');
    const sample = 'Wi mm 0123 iiiiWWWW';
    const widthOf = (variable: string): number => {
      const el = document.createElement('span');
      el.style.fontFamily = `var(${variable})`;
      el.style.fontSize = '16px';
      el.style.whiteSpace = 'nowrap';
      el.textContent = sample;
      document.body.appendChild(el);
      const width = el.getBoundingClientRect().width;
      el.remove();
      return width;
    };

    expect(widthOf('--fd-font-family')).toBeGreaterThan(0);
    expect(widthOf('--fd-font-mono')).toBe(widthOf('--fd-font-family'));
  });
});
