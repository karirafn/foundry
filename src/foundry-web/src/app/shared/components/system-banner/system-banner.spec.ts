import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { Subject } from 'rxjs';
import { SystemBannerComponent } from './system-banner';
import { SystemSignalRService } from '../../../core/services/system-signalr.service';
import { SystemNotification } from '../../../core/models/system-notification.model';
import { DispatchService } from '../../../core/services/dispatch.service';
import { SettingsService } from '../../../core/services/settings.service';
import { ToastService } from '../../../core/services/toast.service';
import { SystemStatusService } from '../../../core/services/system-status.service';
import { CreditsService } from '../../../core/services/credits.service';
import { DeadLettersService } from '../../../core/services/dead-letters.service';
import { PausedHost } from '../../../core/models/settings.model';

const INVALID_MESSAGE = '1 account has an invalid token — enter a new one to resume monitoring.';
const EXPIRING_MESSAGE = '1 account has a token expiring within 14 days — enter a new one before monitoring stops.';

function createMockSignalRService(notifications: SystemNotification[]) {
  const notificationsSignal = signal(notifications);
  const reconnected$ = new Subject<void>();
  return {
    notifications: notificationsSignal.asReadonly(),
    _signal: notificationsSignal,
    reconnected: reconnected$.asObservable(),
    applyDockerAvailability: vi.fn(),
  };
}

function createMockSystemStatusService() {
  return {};
}

function createMockCreditsService() {
  const nextProbeAtSignal = signal<string | null>(null);
  const isCheckingSignal = signal<boolean>(false);

  return {
    nextProbeAt: nextProbeAtSignal.asReadonly(),
    isChecking: isCheckingSignal.asReadonly(),
    checkNow: vi.fn(),
  };
}

function createMockDispatchService() {
  const isPausedSignal = signal(false);
  const usageLimitSignal = signal<string | null>(null);
  const resumingSignal = signal(false);
  const pausedHostsSignal = signal<readonly PausedHost[]>([]);

  return {
    isDispatchPaused: isPausedSignal.asReadonly(),
    usageLimitResetsAt: usageLimitSignal.asReadonly(),
    resuming: resumingSignal.asReadonly(),
    pausedHosts: pausedHostsSignal.asReadonly(),
    packageProxyPause: signal(null).asReadonly(),
    resumeDispatch: vi.fn(),
  };
}

function createMockSettingsService() {
  const imageBuildStatusSignal = signal<'Idle' | 'Building' | 'Failed'>('Idle');
  const imageBuildLogTailSignal = signal<string | null>(null);

  return {
    loadSettings: vi.fn(),
    retryImageBuild: vi.fn(),
    imageBuildStatus: imageBuildStatusSignal.asReadonly(),
    imageBuildLogTail: imageBuildLogTailSignal.asReadonly(),
  };
}

function createMockToastService() {
  return {
    show: vi.fn(),
    dismiss: vi.fn(),
  };
}

function setup(notifications: SystemNotification[] = []) {
  const mockSignalR = createMockSignalRService(notifications);
  const mockDispatch = createMockDispatchService();
  const mockSettings = createMockSettingsService();
  const mockToast = createMockToastService();
  const mockSystemStatus = createMockSystemStatusService();
  const mockCredits = createMockCreditsService();

  TestBed.configureTestingModule({
    imports: [SystemBannerComponent],
    providers: [
      provideRouter([]),
      { provide: SystemSignalRService, useValue: mockSignalR },
      { provide: DispatchService, useValue: mockDispatch },
      { provide: SettingsService, useValue: mockSettings },
      { provide: ToastService, useValue: mockToast },
      { provide: SystemStatusService, useValue: mockSystemStatus },
      { provide: CreditsService, useValue: mockCredits },
      { provide: DeadLettersService, useValue: {} },
    ],
  });

  const fixture = TestBed.createComponent(SystemBannerComponent);
  fixture.detectChanges();
  return { fixture };
}

describe('SystemBannerComponent', () => {
  describe('composition', () => {
    it('should render fd-system-notifications child component', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      expect(el.querySelector('fd-system-notifications')).not.toBeNull();
    });

    it('should render fd-image-build-banner child component', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      expect(el.querySelector('fd-image-build-banner')).not.toBeNull();
    });

    it('should render fd-dispatch-banner child component', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      expect(el.querySelector('fd-dispatch-banner')).not.toBeNull();
    });

    it('should render fd-docker-banner child component', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      expect(el.querySelector('fd-docker-banner')).not.toBeNull();
    });

    it('should render fd-docker-banner before fd-image-build-banner', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const children = Array.from(el.children).map((c) => c.tagName.toLowerCase());
      const dockerIndex = children.indexOf('fd-docker-banner');
      const imageBuildIndex = children.indexOf('fd-image-build-banner');
      expect(dockerIndex).toBeLessThan(imageBuildIndex);
    });

    it('should render fd-database-backup-banner after fd-image-build-banner and before fd-credits-banner', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const children = Array.from(el.children).map((c) => c.tagName.toLowerCase());
      const imageBuildIndex = children.indexOf('fd-image-build-banner');
      expect(children.slice(imageBuildIndex, imageBuildIndex + 2)).toEqual([
        'fd-image-build-banner',
        'fd-database-backup-banner',
      ]);
      expect(children.indexOf('fd-database-backup-banner')).toBeLessThan(children.indexOf('fd-credits-banner'));
    });

    it('should render fd-dead-letters-banner after fd-database-backup-banner and before fd-credits-banner', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const children = Array.from(el.children).map((c) => c.tagName.toLowerCase());
      const databaseBackupIndex = children.indexOf('fd-database-backup-banner');
      expect(children.slice(databaseBackupIndex, databaseBackupIndex + 3)).toEqual([
        'fd-database-backup-banner',
        'fd-dead-letters-banner',
        'fd-credits-banner',
      ]);
    });

    it('should render fd-credits-banner child component', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      expect(el.querySelector('fd-credits-banner')).not.toBeNull();
    });

    it('should render fd-credits-banner before fd-dispatch-banner', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const children = Array.from(el.children).map((c) => c.tagName.toLowerCase());
      const creditsIndex = children.indexOf('fd-credits-banner');
      const dispatchIndex = children.indexOf('fd-dispatch-banner');
      expect(creditsIndex).toBeLessThan(dispatchIndex);
    });

    it('should render fd-dispatch-banner, then fd-account-token-banner, then fd-host-pause-banner', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const children = Array.from(el.children).map((c) => c.tagName.toLowerCase());
      const dispatchIndex = children.indexOf('fd-dispatch-banner');
      expect(dispatchIndex).toBeGreaterThanOrEqual(0);
      expect(children.slice(dispatchIndex, dispatchIndex + 3)).toEqual([
        'fd-dispatch-banner',
        'fd-account-token-banner',
        'fd-host-pause-banner',
      ]);
    });

    it('should render fd-package-proxy-pause-banner directly after fd-host-pause-banner', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const children = Array.from(el.children).map((c) => c.tagName.toLowerCase());
      const hostPauseIndex = children.indexOf('fd-host-pause-banner');
      expect(hostPauseIndex).toBeGreaterThanOrEqual(0);
      expect(children[hostPauseIndex + 1]).toBe('fd-package-proxy-pause-banner');
    });

    it('should render fd-account-token-expiry-banner last, after the partial-pause banners', () => {
      // Arrange / Act
      const { fixture } = setup();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const children = Array.from(el.children).map((c) => c.tagName.toLowerCase());
      expect(children.slice(-3)).toEqual([
        'fd-host-pause-banner',
        'fd-package-proxy-pause-banner',
        'fd-account-token-expiry-banner',
      ]);
    });

    it('should show the invalid-token and expiry banners at once as separate regions', () => {
      // Arrange / Act
      const { fixture } = setup([
        { category: 'account-token', isActive: true, message: INVALID_MESSAGE },
        { category: 'account-token-expiry', isActive: true, message: EXPIRING_MESSAGE },
      ]);
      fixture.detectChanges();
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const invalid = el.querySelector('[aria-label="Account token status"]') as HTMLElement;
      const expiry = el.querySelector('[aria-label="Account token expiry"]') as HTMLElement;
      expect(invalid.hidden).toBe(false);
      expect(expiry.hidden).toBe(false);
      expect(invalid.textContent).toContain(INVALID_MESSAGE);
      expect(expiry.textContent).toContain(EXPIRING_MESSAGE);
      expect(el.querySelectorAll('a.system-banner__details-link[href="/settings/accounts"]').length).toBe(2);
    });
  });

  describe('generic notifications', () => {
    it('should not render a generic notification bar for a credits notification with an empty message', () => {
      // Arrange / Act
      const { fixture } = setup([{ category: 'credits', isActive: true, message: '' }]);
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const notifications = el.querySelector('fd-system-notifications') as HTMLElement;
      expect(notifications.querySelectorAll('.system-banner__bar').length).toBe(0);
      expect(notifications.querySelectorAll('[role="alert"]').length).toBe(0);
    });

    it('should not render a generic notification bar for an unknown category', () => {
      // Arrange / Act
      const { fixture } = setup([{ category: 'something-new', isActive: true, message: 'Hello' }]);
      const el = fixture.nativeElement as HTMLElement;

      // Assert
      const notifications = el.querySelector('fd-system-notifications') as HTMLElement;
      expect(notifications.querySelectorAll('.system-banner__bar').length).toBe(0);
    });
  });
});
