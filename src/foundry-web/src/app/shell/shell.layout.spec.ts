import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Subject } from 'rxjs';
import { page } from 'vitest/browser';
import { ShellComponent } from './shell';
import { SystemSignalRService } from '../core/services/system-signalr.service';
import { SettingsService } from '../core/services/settings.service';
import { AccountService } from '../features/settings/accounts/account.service';
import { DispatchService } from '../core/services/dispatch.service';
import { CreditsService } from '../core/services/credits.service';
import { UsageService } from '../core/services/usage.service';
import { FakeHubTransport, provideFakeHubs } from '../core/testing/fake-hub-transport';
import { FakeConnectionGate, provideFakeConnectionGate } from '../core/testing/fake-connection-gate';

@Component({ template: '' })
class StubPageComponent {}

function render(): HTMLElement {
  const settings = {
    isColdBuildBlocking: signal(false).asReadonly(),
    hasUsableImage: signal<boolean | null>(true).asReadonly(),
    imageBuildStatus: signal('Idle').asReadonly(),
    imageBuildLogTail: signal(null).asReadonly(),
    settings: signal(null).asReadonly(),
    authSettings: signal(null),
    loadSettings: () => {},
  };
  const accounts = {
    accounts: signal([{ id: '1' }]).asReadonly(),
    loading: signal(false).asReadonly(),
    srAnnouncement: signal('').asReadonly(),
    loadAccounts: () => {},
  };
  const dispatch = {
    isDispatchPaused: signal(false).asReadonly(),
    usageLimitResetsAt: signal(null).asReadonly(),
    resuming: signal(false).asReadonly(),
    pausedHosts: signal([]).asReadonly(),
    packageProxyPause: signal(null).asReadonly(),
    resumeDispatch: () => {},
    updateFromSettings: () => {},
  };
  const signalR = {
    notifications: signal([]).asReadonly(),
    reconnected: new Subject<void>(),
    creditsNotification: new Subject<void>(),
    applyDockerAvailability: () => {},
  };
  const credits = {
    nextProbeAt: signal<string | null>(null).asReadonly(),
    isChecking: signal<boolean>(false).asReadonly(),
    checkNow: () => {},
    updateFromCredentials: () => {},
  };
  const usage = {
    snapshot: signal(null).asReadonly(),
    refreshState: signal('idle').asReadonly(),
    refresh: () => {},
  };
  const workerHub = new FakeHubTransport();
  workerHub.invokeResult = () => Promise.resolve({ workerActivities: [], agentActivities: [] });
  TestBed.configureTestingModule({
    imports: [ShellComponent],
    providers: [
      provideRouter([{ path: '**', component: StubPageComponent }]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideFakeHubs({ workers: workerHub, suggestions: new FakeHubTransport() }),
      provideFakeConnectionGate(new FakeConnectionGate()),
      { provide: SettingsService, useValue: settings },
      { provide: AccountService, useValue: accounts },
      { provide: DispatchService, useValue: dispatch },
      { provide: SystemSignalRService, useValue: signalR },
      { provide: CreditsService, useValue: credits },
      { provide: UsageService, useValue: usage },
    ],
  });
  const fixture = TestBed.createComponent(ShellComponent);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('shell layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it('centres the logo text with the status cluster at 390px', async () => {
    // Arrange
    await page.viewport(390, 800);
    const shell = render();
    const logo = shell.querySelector('.app-header__logo') as HTMLElement;
    const status = shell.querySelector('.app-header__status') as HTMLElement;
    const textRange = document.createRange();
    textRange.selectNodeContents(logo);

    // Act
    const logoTextCentre = (textRange.getBoundingClientRect().top + textRange.getBoundingClientRect().bottom) / 2;
    const statusRect = status.getBoundingClientRect();

    // Assert
    expect(Math.abs(logoTextCentre - (statusRect.top + statusRect.bottom) / 2)).toBeLessThanOrEqual(1);
  });
});
