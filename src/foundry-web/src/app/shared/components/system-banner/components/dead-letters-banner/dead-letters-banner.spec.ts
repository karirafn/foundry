import { TestBed } from '@angular/core/testing';
import { WritableSignal, signal } from '@angular/core';
import { Observable, Subject, of, throwError } from 'rxjs';
import { vi } from 'vitest';
import {
  DISCARD_FAILED_TOAST,
  DeadLettersBannerComponent,
  REPLAY_FAILED_TOAST,
} from './dead-letters-banner';
import { SystemSignalRService } from '../../../../../core/services/system-signalr.service';
import { SystemStatusService } from '../../../../../core/services/system-status.service';
import { DeadLettersService } from '../../../../../core/services/dead-letters.service';
import { ToastService } from '../../../../../core/services/toast.service';
import { ConfirmDialogService, ConfirmOptions } from '../../../confirm-dialog/confirm-dialog.service';
import { SystemStatusResponse } from '../../../../../core/models/system-status.model';
import {
  DEAD_LETTERS_NOTIFICATION_CATEGORY,
  SystemNotification,
} from '../../../../../core/models/system-notification.model';

const THREE = '3 internal events could not be delivered: IssueDetected (2), MergeRequested (1).';
const ONE = '1 internal event could not be delivered: IssueDetected (1).';

function deadLetters(message: string): SystemNotification {
  return { category: DEAD_LETTERS_NOTIFICATION_CATEGORY, isActive: true, message };
}

function status(deadLetterCount: number): SystemStatusResponse {
  return {
    dockerAvailable: true,
    invalidTokenAccountCount: 0,
    accountTokenMessage: null,
    expiringTokenAccountCount: 0,
    expiredTokenAccountCount: 0,
    accountTokenExpiryMessage: null,
    databaseBackupMessage: null,
    deadLetterCount,
    deadLetterMessage: deadLetterCount > 0 ? THREE : null,
  };
}

interface Doubles {
  replay: ReturnType<typeof vi.fn<() => Observable<number>>>;
  discard: ReturnType<typeof vi.fn<() => Observable<number>>>;
  refresh: ReturnType<typeof vi.fn<() => Observable<SystemStatusResponse>>>;
  confirm: ReturnType<typeof vi.fn<(options: ConfirmOptions) => Promise<boolean>>>;
  show: ReturnType<typeof vi.fn<(message: string) => void>>;
}

function setup(initial: SystemNotification[] = [deadLetters(THREE)]) {
  const notificationsSignal: WritableSignal<SystemNotification[]> = signal(initial);
  const doubles: Doubles = {
    replay: vi.fn<() => Observable<number>>(() => of(3)),
    discard: vi.fn<() => Observable<number>>(() => of(3)),
    refresh: vi.fn<() => Observable<SystemStatusResponse>>(() => of(status(3))),
    confirm: vi.fn<(options: ConfirmOptions) => Promise<boolean>>(() => Promise.resolve(true)),
    show: vi.fn<(message: string) => void>(),
  };

  TestBed.configureTestingModule({
    imports: [DeadLettersBannerComponent],
    providers: [
      { provide: SystemSignalRService, useValue: { notifications: notificationsSignal.asReadonly() } },
      { provide: SystemStatusService, useValue: { refresh: doubles.refresh } },
      { provide: DeadLettersService, useValue: { replay: doubles.replay, discard: doubles.discard } },
      { provide: ConfirmDialogService, useValue: { confirm: doubles.confirm } },
      { provide: ToastService, useValue: { show: doubles.show } },
    ],
  });

  const fixture = TestBed.createComponent(DeadLettersBannerComponent);
  fixture.detectChanges();
  TestBed.flushEffects();
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;

  const setNotifications = (notifications: SystemNotification[]): void => {
    notificationsSignal.set(notifications);
    fixture.detectChanges();
    TestBed.flushEffects();
    fixture.detectChanges();
  };

  return { fixture, el, setNotifications, doubles, component: fixture.componentInstance };
}

function region(el: HTMLElement): HTMLElement {
  return el.querySelector('[role="region"][aria-label="Undelivered events"]') as HTMLElement;
}

function announcer(el: HTMLElement): HTMLElement {
  return el.querySelector('.sr-only[role="status"]') as HTMLElement;
}

function button(el: HTMLElement, label: string): HTMLButtonElement {
  return Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === label) as HTMLButtonElement;
}

describe('DeadLettersBannerComponent', () => {
  describe('banner', () => {
    beforeEach(() => {
      vi.useFakeTimers();
    });

    afterEach(() => {
      vi.useRealTimers();
    });

    it('should hide the region when there is no dead-letters notification', () => {
      // Arrange / Act
      const { el } = setup([{ category: 'docker', isActive: true, message: '' }]);

      // Assert
      expect(region(el).hidden).toBe(true);
    });

    it.each([THREE, ONE])('should show the server-built message "%s"', (message) => {
      // Arrange / Act
      const { el } = setup([deadLetters(message)]);

      // Assert
      expect(region(el).hidden).toBe(false);
      expect(el.querySelector('.system-banner__message')?.textContent?.trim()).toBe(message);
    });

    it('should appear without a reload when a broadcast arrives', () => {
      // Arrange
      const { el, setNotifications } = setup([]);

      // Act
      setNotifications([deadLetters(ONE)]);

      // Assert
      expect(region(el).hidden).toBe(false);
      expect(announcer(el).textContent?.trim()).toBe(ONE);
    });

    it('should not announce the first value', () => {
      // Arrange / Act
      const { el } = setup([deadLetters(THREE)]);

      // Assert
      expect(announcer(el).textContent?.trim()).toBe('');
    });

    it('should announce a changed message once, then clear the announcement', () => {
      // Arrange
      const { el, fixture, setNotifications } = setup([deadLetters(ONE)]);

      // Act
      setNotifications([deadLetters(THREE)]);

      // Assert — announced
      expect(announcer(el).textContent?.trim()).toBe(THREE);

      // Act — let the clearing timeout run
      vi.advanceTimersByTime(0);
      fixture.detectChanges();

      // Assert — cleared so later renders never re-announce
      expect(announcer(el).textContent?.trim()).toBe('');
    });

    it('should announce when the banner clears', () => {
      // Arrange
      const { el, setNotifications } = setup([deadLetters(THREE)]);

      // Act
      setNotifications([]);

      // Assert
      expect(region(el).hidden).toBe(true);
      expect(announcer(el).textContent?.trim()).toBe('Undelivered events cleared.');
    });

    it('should keep the announcer outside the hidden region', () => {
      // Arrange / Act
      const { el } = setup([]);

      // Assert
      expect(region(el).contains(announcer(el))).toBe(false);
      expect(announcer(el).getAttribute('aria-atomic')).toBe('true');
    });
  });

  describe('replay', () => {
    it('should replay and then re-read the status', async () => {
      // Arrange
      const { component, doubles } = setup();

      // Act
      await component.replay();

      // Assert
      expect(doubles.replay).toHaveBeenCalledTimes(1);
      expect(doubles.refresh).toHaveBeenCalledTimes(1);
      expect(doubles.show).not.toHaveBeenCalled();
    });

    it('should show a toast and keep the banner when the request fails', async () => {
      // Arrange
      const { component, doubles, el, fixture } = setup();
      doubles.replay.mockReturnValue(throwError(() => new Error('500')));

      // Act
      await component.replay();
      fixture.detectChanges();

      // Assert
      expect(doubles.show).toHaveBeenCalledWith(REPLAY_FAILED_TOAST);
      expect(region(el).hidden).toBe(false);
      expect(button(el, 'Replay').disabled).toBe(false);
    });

    it('should disable both buttons while the request is in progress', () => {
      // Arrange
      const { component, doubles, el, fixture } = setup();
      doubles.replay.mockReturnValue(new Subject<number>());

      // Act
      void component.replay();
      fixture.detectChanges();

      // Assert
      expect(button(el, 'Replay').disabled).toBe(true);
      expect(button(el, 'Discard').disabled).toBe(true);
    });

    it('should not send a second request while one is in progress', () => {
      // Arrange
      const { component, doubles } = setup();
      doubles.replay.mockReturnValue(new Subject<number>());

      // Act
      void component.replay();
      void component.replay();

      // Assert
      expect(doubles.replay).toHaveBeenCalledTimes(1);
    });
  });

  describe('discard', () => {
    it('should ask with the count read from the status', async () => {
      // Arrange
      const { component, doubles } = setup();

      // Act
      await component.discard();

      // Assert
      expect(doubles.confirm).toHaveBeenCalledWith(
        expect.objectContaining({
          title: 'Discard 3 undelivered events?',
          message: 'What they would have changed is lost.',
          confirmLabel: 'Discard',
          destructive: true,
        })
      );
    });

    it('should name one event in the singular', async () => {
      // Arrange
      const { component, doubles } = setup();
      doubles.refresh.mockReturnValue(of(status(1)));

      // Act
      await component.discard();

      // Assert
      expect(doubles.confirm).toHaveBeenCalledWith(expect.objectContaining({ title: 'Discard 1 undelivered event?' }));
    });

    it('should discard once confirmed and then re-read the status', async () => {
      // Arrange
      const { component, doubles } = setup();

      // Act
      await component.discard();

      // Assert
      expect(doubles.discard).toHaveBeenCalledTimes(1);
      expect(doubles.refresh).toHaveBeenCalledTimes(2);
    });

    it('should not discard when the dialog is cancelled', async () => {
      // Arrange
      const { component, doubles, el, fixture } = setup();
      doubles.confirm.mockResolvedValue(false);

      // Act
      await component.discard();
      fixture.detectChanges();

      // Assert
      expect(doubles.discard).not.toHaveBeenCalled();
      expect(button(el, 'Discard').disabled).toBe(false);
    });

    it('should not ask when no event is undelivered any more', async () => {
      // Arrange
      const { component, doubles } = setup();
      doubles.refresh.mockReturnValue(of(status(0)));

      // Act
      await component.discard();

      // Assert
      expect(doubles.confirm).not.toHaveBeenCalled();
      expect(doubles.discard).not.toHaveBeenCalled();
    });

    it('should show a toast and keep the banner when the discard fails', async () => {
      // Arrange
      const { component, doubles, el, fixture } = setup();
      doubles.discard.mockReturnValue(throwError(() => new Error('500')));

      // Act
      await component.discard();
      fixture.detectChanges();

      // Assert
      expect(doubles.show).toHaveBeenCalledWith(DISCARD_FAILED_TOAST);
      expect(region(el).hidden).toBe(false);
    });

    it('should show a toast when the count cannot be read', async () => {
      // Arrange
      const { component, doubles } = setup();
      doubles.refresh.mockReturnValue(throwError(() => new Error('500')));

      // Act
      await component.discard();

      // Assert
      expect(doubles.show).toHaveBeenCalledWith(DISCARD_FAILED_TOAST);
      expect(doubles.confirm).not.toHaveBeenCalled();
    });

    it('should disable both buttons while the dialog is open', () => {
      // Arrange
      const { component, doubles, el, fixture } = setup();
      doubles.confirm.mockReturnValue(new Promise<boolean>(() => undefined));

      // Act
      void component.discard();
      fixture.detectChanges();

      // Assert
      expect(button(el, 'Replay').disabled).toBe(true);
      expect(button(el, 'Discard').disabled).toBe(true);
    });
  });
});
