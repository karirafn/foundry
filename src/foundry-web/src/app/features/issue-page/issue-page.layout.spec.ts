import { ApplicationRef, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, RouterLink, RouterOutlet, provideRouter, withInMemoryScrolling } from '@angular/router';
import { ViewportScroller } from '@angular/common';
import { of } from 'rxjs';
import { page } from 'vitest/browser';
import { ContentViewportScroller } from '../../core/services/content-viewport-scroller';
import { IssueSignalRService } from '../../core/services/issue-signalr.service';
import { SettingsService } from '../../core/services/settings.service';
import { WorkerSignalRService } from '../../core/services/worker-signalr.service';
import { provideFakeConnectionGate } from '../../core/testing/fake-connection-gate';
import { HISTORY_ORIGIN } from './issue-origin';
import { IssuePageComponent } from './issue-page';

@Component({
  selector: 'fd-list-stub',
  imports: [RouterLink],
  template: `<div style="height: 3000px"><a id="row" [routerLink]="['/issues', 'f']" [state]="origin">Open issue</a></div>`,
})
class ListStubComponent {
  protected readonly origin = HISTORY_ORIGIN;
}

@Component({
  selector: 'fd-issue-page-layout-host',
  imports: [RouterOutlet],
  template: `<main class="app-content" style="height: 400px; overflow: auto"><router-outlet /></main>`,
})
class ShellHostComponent {}

describe('issue page breadcrumb', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it('restores the History list scroll position inside main.app-content', async () => {
    // Arrange
    await page.viewport(1000, 900);
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter(
          [
            { path: 'issues', component: ListStubComponent },
            { path: 'issues/:id', component: IssuePageComponent },
          ],
          withInMemoryScrolling({ scrollPositionRestoration: 'enabled' }),
        ),
        { provide: ViewportScroller, useClass: ContentViewportScroller },
        provideFakeConnectionGate(),
        { provide: SettingsService, useValue: { settings: signal(null), loadSettings: () => Promise.resolve() } },
        {
          provide: IssueSignalRService,
          useValue: { on: () => {}, off: () => {}, onReconnected: () => {}, connectionStatus: signal('connected') },
        },
        {
          provide: WorkerSignalRService,
          useValue: {
            activeAgentCount: signal(0),
            activityForIssue: () => null,
            agentActivityForIssue: () => null,
            agentActivityForRun: () => null,
            roleRuns: signal([]),
            connectionStatus: signal('connected'),
            activityFor: () => null,
            logStreamFor: () => null,
            streamLog: () => of(),
          },
        },
      ],
    });
    vi.spyOn(console, 'log').mockImplementation(() => undefined);
    // Bootstrapping, not createComponent, is what starts the router's initial navigation and its scroll restoration.
    const host = document.createElement('fd-issue-page-layout-host');
    document.body.appendChild(host);
    const appRef = TestBed.inject(ApplicationRef);
    const componentRef = appRef.bootstrap(ShellHostComponent, host);
    const router = TestBed.inject(Router);
    const settle = async () => {
      await appRef.whenStable();
      await new Promise((resolve) => setTimeout(resolve, 50));
    };
    await router.navigateByUrl('/issues');
    await settle();
    const main = host.querySelector('main.app-content') as HTMLElement;
    main.scrollTop = 700;
    await new Promise((resolve) => setTimeout(resolve, 50));
    const scrolled = main.scrollTop;

    // Act
    (host.querySelector('#row') as HTMLElement).click();
    await settle();
    expect(main.scrollTop).toBe(0);
    (host.querySelector('nav[aria-label="Breadcrumb"] a') as HTMLElement).click();
    await settle();

    // Assert
    expect(scrolled).toBeGreaterThan(0);
    expect(router.url).toBe('/issues');
    expect(main.scrollTop).toBe(scrolled);
    componentRef.destroy();
    host.remove();
  });
});
