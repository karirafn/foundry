import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { page } from 'vitest/browser';
import { SignInPageComponent } from './sign-in-page';
import { FakeBrowserLocation, provideFakeBrowserLocation } from '../../core/testing/fake-browser-location';

function overflowing(host: HTMLElement): string[] {
  const box = host.getBoundingClientRect();
  return Array.from(host.querySelectorAll<HTMLElement>('*'))
    .filter((el) => el.getClientRects().length > 0)
    .filter((el) => {
      const r = el.getBoundingClientRect();
      return r.width > 0 && (r.left < box.left - 0.5 || r.right > box.right + 0.5);
    })
    .map((el) => String(el.className || el.tagName));
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('sign-in page layout', () => {
  let original: { width: number; height: number };

  beforeEach(() => {
    original = { width: window.innerWidth, height: window.innerHeight };
  });

  afterEach(async () => page.viewport(original.width, original.height));

  /** Renders the page after a wrong key, so the error line is measured too. */
  async function render(width: number, height: number): Promise<HTMLElement> {
    await page.viewport(width, height);
    TestBed.configureTestingModule({
      imports: [SignInPageComponent],
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideFakeBrowserLocation(new FakeBrowserLocation('/sign-in')),
      ],
    });
    const fixture = TestBed.createComponent(SignInPageComponent);
    await fixture.whenStable();
    const host = fixture.nativeElement as HTMLElement;
    const input = host.querySelector('input') as HTMLInputElement;
    input.value = 'x'.repeat(200);
    input.dispatchEvent(new Event('input'));
    (host.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit', { cancelable: true }));
    TestBed.inject(HttpTestingController).expectOne('/api/session').flush(null, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable();
    return host;
  }

  it('centres the card both ways at desktop width without overflow', async () => {
    // Act
    const host = await render(1366, 900);

    // Assert
    const card = host.querySelector('.sign-in__card') as HTMLElement;
    const r = card.getBoundingClientRect();
    expect(r.width).toBe(400);
    expect(Math.abs(r.left - (1366 - r.right))).toBeLessThanOrEqual(1);
    expect(Math.abs(r.top - (900 - r.bottom))).toBeLessThanOrEqual(1);
    expect(host.querySelector('[role="alert"]')!.getBoundingClientRect().height).toBeGreaterThan(0);
    expect(overflowing(host)).toEqual([]);
  });

  it('fills the phone width minus the page padding without overflow', async () => {
    // Act
    const host = await render(320, 640);

    // Assert
    const main = host.querySelector('.sign-in') as HTMLElement;
    const padding = parseFloat(getComputedStyle(main).paddingLeft);
    const r = (host.querySelector('.sign-in__card') as HTMLElement).getBoundingClientRect();
    expect(padding).toBeGreaterThan(0);
    expect(r.left).toBeCloseTo(padding, 0);
    expect(r.right).toBeCloseTo(320 - padding, 0);
    expect(Math.abs(r.top - (640 - r.bottom))).toBeLessThanOrEqual(1);
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(320);
    expect(overflowing(host)).toEqual([]);
  });
});
