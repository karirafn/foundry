import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { page } from 'vitest/browser';
import { RateBudgetPanelComponent } from './rate-budget-panel';

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('rate budget panel layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it('scrolls the table inside its card at 390px without widening the page', async () => {
    // Arrange
    await page.viewport(390, 800);
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const fixture = TestBed.createComponent(RateBudgetPanelComponent);
    document.body.appendChild(fixture.nativeElement);
    TestBed.inject(HttpTestingController).expectOne('/api/rate-budget').flush({
      budgets: [
        {
          budget: 'GitHubRest',
          displayName: 'GitHub REST',
          remaining: 1000,
          limit: 5000,
          resetAt: '2026-08-31T13:00:00Z',
          observedAt: '2026-08-31T12:00:00Z',
          floor: 500,
          health: 'Healthy',
        },
      ],
    });
    await fixture.whenStable();
    fixture.detectChanges();

    // Act
    const scroll = (fixture.nativeElement as HTMLElement).querySelector('[role="region"]') as HTMLElement;

    // Assert
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(window.innerWidth);
    expect(scroll.scrollWidth).toBeGreaterThan(scroll.clientWidth);
    expect(scroll.tabIndex).toBe(0);
    expect(scroll.getAttribute('aria-label')).toBe('Provider rate budget');
    fixture.nativeElement.remove();
  });
});
