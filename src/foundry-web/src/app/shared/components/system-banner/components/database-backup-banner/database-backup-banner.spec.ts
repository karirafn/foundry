import { TestBed } from '@angular/core/testing';
import { WritableSignal, signal } from '@angular/core';
import { vi } from 'vitest';
import { DatabaseBackupBannerComponent } from './database-backup-banner';
import { SystemSignalRService } from '../../../../../core/services/system-signalr.service';
import { SystemStatusService } from '../../../../../core/services/system-status.service';
import {
  DATABASE_BACKUP_NOTIFICATION_CATEGORY,
  SystemNotification,
} from '../../../../../core/models/system-notification.model';

const FAILED = 'The last database backup failed. Foundry tries again every hour; the log has the cause.';
const SAME_DISK =
  'Database backups are on the same disk as the database, so losing that disk loses both. Set Backup:Directory to another disk.';

function databaseBackup(message: string): SystemNotification {
  return { category: DATABASE_BACKUP_NOTIFICATION_CATEGORY, isActive: true, message };
}

function setup(initial: SystemNotification[] = []) {
  const notificationsSignal: WritableSignal<SystemNotification[]> = signal(initial);

  TestBed.configureTestingModule({
    imports: [DatabaseBackupBannerComponent],
    providers: [
      { provide: SystemSignalRService, useValue: { notifications: notificationsSignal.asReadonly() } },
      { provide: SystemStatusService, useValue: {} },
    ],
  });

  const fixture = TestBed.createComponent(DatabaseBackupBannerComponent);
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

  return { fixture, el, setNotifications };
}

function region(el: HTMLElement): HTMLElement {
  return el.querySelector('[role="region"][aria-label="Database backup"]') as HTMLElement;
}

function announcer(el: HTMLElement): HTMLElement {
  return el.querySelector('.sr-only[role="status"]') as HTMLElement;
}

describe('DatabaseBackupBannerComponent', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('should hide the region when there is no database-backup notification', () => {
    // Arrange / Act
    const { el } = setup([{ category: 'docker', isActive: true, message: '' }]);

    // Assert
    expect(region(el).hidden).toBe(true);
  });

  it.each([FAILED, SAME_DISK])('should show the server-built message "%s"', (message) => {
    // Arrange / Act
    const { el } = setup([databaseBackup(message)]);

    // Assert
    expect(region(el).hidden).toBe(false);
    expect(el.querySelector('.system-banner__message')?.textContent?.trim()).toBe(message);
  });

  it('should not announce the first value', () => {
    // Arrange / Act
    const { el } = setup([databaseBackup(FAILED)]);

    // Assert
    expect(announcer(el).textContent?.trim()).toBe('');
  });

  it('should announce a changed message once, then clear the announcement', () => {
    // Arrange
    const { el, fixture, setNotifications } = setup([databaseBackup(SAME_DISK)]);

    // Act
    setNotifications([databaseBackup(FAILED)]);

    // Assert — announced
    expect(announcer(el).textContent?.trim()).toBe(FAILED);

    // Act — let the clearing timeout run
    vi.advanceTimersByTime(0);
    fixture.detectChanges();

    // Assert — cleared so later renders never re-announce
    expect(announcer(el).textContent?.trim()).toBe('');
  });

  it('should announce a cleared message when the banner clears', () => {
    // Arrange
    const { el, setNotifications } = setup([databaseBackup(FAILED)]);

    // Act
    setNotifications([]);

    // Assert
    expect(region(el).hidden).toBe(true);
    expect(announcer(el).textContent?.trim()).toBe('Database backup warning cleared.');
  });

  it('should keep the announcer outside the hidden region', () => {
    // Arrange / Act
    const { el } = setup([]);

    // Assert
    expect(region(el).contains(announcer(el))).toBe(false);
    expect(announcer(el).getAttribute('aria-atomic')).toBe('true');
  });
});
