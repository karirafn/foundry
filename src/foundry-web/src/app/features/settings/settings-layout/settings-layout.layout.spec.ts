import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { NEVER } from 'rxjs';
import { Component, signal } from '@angular/core';
import { page } from 'vitest/browser';
import { SettingsLayoutComponent } from './settings-layout';
import { SystemSignalRService } from '../../../core/services/system-signalr.service';
import { SettingsService } from '../../../core/services/settings.service';

@Component({ template: '<h2>Repositories</h2>' })
class StubPageComponent {}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('settings layout strip', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it('scrolls the last link into view at 390px and keeps labels on one line', async () => {
    // Arrange
    await page.viewport(390, 800);
    await document.fonts.load('16px FdLayoutTest');
    TestBed.configureTestingModule({
      providers: [
        SettingsService,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          {
            path: 'settings',
            component: SettingsLayoutComponent,
            children: [{ path: 'repositories', component: StubPageComponent }],
          },
        ]),
        {
          provide: SystemSignalRService,
          useValue: { reconnected: NEVER, reloadTrigger: NEVER, loginSessionUpdate: NEVER, notifications: signal([]).asReadonly() },
        },
      ],
    });
    const harness = await RouterTestingHarness.create();
    const http = TestBed.inject(HttpTestingController);
    await harness.navigateByUrl('/settings/repositories');
    http.expectOne('/api/settings').flush({
      maxConcurrent: 3,
      timeoutMinutes: 60,
      probeIntervalMinutes: 60,
      usageLimitResetsAt: null,
      isDispatchPaused: false,
      autoResumeOnUsageReset: true,
      imageTag: 'foundry-worker:local',
      buildEnabled: true,
      nestedDockerEnabled: false,
      imageBuildStatus: 'Idle',
      lastImageBuildError: null,
      hasUsableImage: false,
    });
    http.expectOne('/api/credentials').flush({
      accountId: '00000000-0000-0000-0000-000000000001',
      authMode: 'ApiKey',
      oAuthStatus: 'NotConfigured',
      subscriptionType: null,
      oAuthAccountEmail: null,
      oAuthAccountOrgName: null,
    });
    await harness.fixture.whenStable();
    harness.fixture.detectChanges();
    const nav = (harness.fixture.nativeElement as HTMLElement).querySelector('nav') as HTMLElement;
    const link = nav.querySelector('[aria-current="page"]') as HTMLElement;

    // Act
    await vi.waitFor(() => expect(nav.scrollLeft).toBeGreaterThan(0));
    await vi.waitFor(() => {
      const navRect = nav.getBoundingClientRect();
      const linkRect = link.getBoundingClientRect();
      expect(linkRect.left).toBeGreaterThanOrEqual(navRect.left - 1);
      expect(linkRect.right).toBeLessThanOrEqual(navRect.right + 1);
    }, { timeout: 5000 });

    // Assert
    expect(link.textContent?.trim()).toBe('Repositories');
    expect(getComputedStyle(link).whiteSpace).toBe('nowrap');
  });
});
