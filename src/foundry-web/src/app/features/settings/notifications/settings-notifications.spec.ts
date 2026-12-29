import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { FakeNotificationApi, provideNotificationApi } from '../../../core/testing/fake-notification-api';
import { NOTIFICATIONS_STORAGE_KEY } from '../../../core/services/browser-notifications.service';
import { SettingsNotificationsComponent } from './settings-notifications';

const BLOCKED_TEXT =
  "Your browser blocks notifications for Foundry. Allow them in the browser's site settings, then turn this on.";
const UNSUPPORTED_TEXT = "This browser can't show notifications here. They need HTTPS or localhost.";

async function setup(api: FakeNotificationApi | null = new FakeNotificationApi()) {
  TestBed.configureTestingModule({
    imports: [SettingsNotificationsComponent],
    providers: [provideNotificationApi(api)],
  });
  const fixture = TestBed.createComponent(SettingsNotificationsComponent);
  await fixture.whenStable();
  const el = fixture.nativeElement as HTMLElement;
  const toggle = () => el.querySelector<HTMLInputElement>('input[role="switch"]')!;
  const notice = () => el.querySelector('.general-settings__callout > span:last-child')?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  const click = async () => {
    toggle().click();
    await fixture.whenStable();
    await fixture.whenStable();
  };
  return { fixture, el, toggle, notice, click, api };
}

describe('SettingsNotificationsComponent', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
  });

  it('shows one switch with its label and the text on where it applies', async () => {
    // Arrange / Act
    const { el, toggle } = await setup();

    // Assert
    expect(el.querySelectorAll('input[role="switch"]')).toHaveLength(1);
    expect(toggle().labels![0].textContent!.trim()).toBe('Notify me when an issue needs me');
    expect(el.textContent).toContain(
      'Applies to this browser. Notifications show while Foundry is open in a background tab.',
    );
  });

  it('is off with no notice when nothing is stored', async () => {
    // Arrange / Act
    const { toggle, notice } = await setup();

    // Assert
    expect(toggle().checked).toBe(false);
    expect(toggle().disabled).toBe(false);
    expect(notice()).toBe('');
  });

  it('has no Save button', async () => {
    // Arrange / Act
    const { el } = await setup();

    // Assert
    expect(el.querySelector('button')).toBeNull();
  });

  it('asks for the permission when turned on, and is on at once when granted', async () => {
    // Arrange
    const { toggle, click, api } = await setup();

    // Act
    await click();

    // Assert
    expect(api!.prompts).toBe(1);
    expect(toggle().checked).toBe(true);
    expect(localStorage.getItem(NOTIFICATIONS_STORAGE_KEY)).toBe('on');
  });

  it('does not ask for the permission on load', async () => {
    // Arrange / Act
    const { api } = await setup();

    // Assert
    expect(api!.prompts).toBe(0);
  });

  it('stays off with the blocked notice when the prompt is denied', async () => {
    // Arrange
    const api = new FakeNotificationApi();
    api.promptAnswer = 'denied';
    const { toggle, notice, click } = await setup(api);

    // Act
    await click();

    // Assert
    expect(toggle().checked).toBe(false);
    expect(notice()).toBe(BLOCKED_TEXT);
  });

  it('stays off with the blocked notice when the prompt is dismissed', async () => {
    // Arrange
    const api = new FakeNotificationApi();
    api.promptAnswer = 'default';
    const { toggle, notice, click } = await setup(api);

    // Act
    await click();

    // Assert
    expect(toggle().checked).toBe(false);
    expect(notice()).toBe(BLOCKED_TEXT);
  });

  it('shows off with the blocked notice when a stored on lost its permission', async () => {
    // Arrange
    localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on');

    // Act
    const { toggle, notice } = await setup(new FakeNotificationApi());

    // Assert
    expect(toggle().checked).toBe(false);
    expect(notice()).toBe(BLOCKED_TEXT);
  });

  it('disables the switch with the unsupported notice without the Notification API or a secure context', async () => {
    // Arrange / Act
    const { toggle, notice } = await setup(null);

    // Assert
    expect(toggle().disabled).toBe(true);
    expect(toggle().checked).toBe(false);
    expect(notice()).toBe(UNSUPPORTED_TEXT);
  });

  it('turns off at once when switched off', async () => {
    // Arrange
    const api = new FakeNotificationApi();
    api.permission = 'granted';
    localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on');
    const { toggle, click } = await setup(api);

    // Act
    await click();

    // Assert
    expect(toggle().checked).toBe(false);
    expect(localStorage.getItem(NOTIFICATIONS_STORAGE_KEY)).toBe('off');
  });
});
