import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { page } from 'vitest/browser';

@Component({
  selector: 'fd-page-layout-host',
  styleUrl: './page.layout.spec.scss',
  template: `<section class="frame">
    <header class="header">
      <div>
        <h1 class="heading">Title</h1>
        <p class="subtitle">Subtitle</p>
      </div>
    </header>
    <div class="body">Body</div>
  </section>`,
})
class HostComponent {}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('page frame partial', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  async function measure(width: number): Promise<{ left: number; top: number; bodyTop: number; heading: number; subtitleFontSize: string; subtitleColor: string }> {
    await page.viewport(width, 800);
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const h1 = root.querySelector('h1') as HTMLElement;
    const rect = h1.getBoundingClientRect();
    const subtitle = getComputedStyle(root.querySelector('.subtitle') as HTMLElement);
    return {
      left: rect.left,
      top: rect.top - root.getBoundingClientRect().top,
      bodyTop: (root.querySelector('.body') as HTMLElement).getBoundingClientRect().top,
      heading: rect.height,
      subtitleFontSize: subtitle.fontSize,
      subtitleColor: subtitle.color,
    };
  }

  it('starts the heading 24px from the left at 1440px', async () => {
    const m = await measure(1440);
    expect(m.left).toBe(24);
    expect(m.top).toBe(24);
  });

  it('starts the heading 16px from the left at 390px', async () => {
    const m = await measure(390);
    expect(m.left).toBe(16);
    expect(m.top).toBe(16);
  });

  it('gives the heading a 24px line height and the subtitle 0.875rem in the secondary text colour', async () => {
    const m = await measure(1440);
    const secondary = document.createElement('span');
    secondary.style.color = 'var(--fd-text-secondary)';
    document.body.appendChild(secondary);
    const expected = getComputedStyle(secondary).color;
    secondary.remove();

    expect(m.heading).toBe(24);
    expect(m.subtitleFontSize).toBe('14px');
    expect(m.subtitleColor).toBe(expected);
  });

  it('puts 24px between the header and the body', async () => {
    const m = await measure(1440);
    const fixtureHeader = document.querySelector('.header') as HTMLElement;
    expect(m.bodyTop - fixtureHeader.getBoundingClientRect().bottom).toBe(24);
  });
});
