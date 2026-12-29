import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { FakeNotificationApi, provideNotificationApi } from '../testing/fake-notification-api';
import { BrowserNotificationsService, NOTIFICATIONS_STORAGE_KEY } from './browser-notifications.service';

function setup(api: FakeNotificationApi | null = new FakeNotificationApi()) {
  TestBed.configureTestingModule({ providers: [provideNotificationApi(api)] });
  return { svc: TestBed.inject(BrowserNotificationsService), api };
}

const NOTICE = { title: '#1 needs you: Checks red', body: 'Fix it', tag: 'a:t' };

describe('BrowserNotificationsService', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
  });

  it('is off with no stored choice', () => {
    expect(setup().svc.state()).toBe('off');
  });

  it('is unsupported without the Notification API or a secure context', () => {
    expect(setup(null).svc.state()).toBe('unsupported');
  });

  it('prompts when turned on with the permission undecided, and is on and stored once granted', async () => {
    // Arrange
    const { svc, api } = setup();

    // Act
    await svc.turnOn();

    // Assert
    expect(api!.prompts).toBe(1);
    expect(svc.state()).toBe('on');
    expect(localStorage.getItem(NOTIFICATIONS_STORAGE_KEY)).toBe('on');
  });

  it('does not prompt when the permission is already granted', async () => {
    // Arrange
    const api = new FakeNotificationApi();
    api.permission = 'granted';
    const { svc } = setup(api);

    // Act
    await svc.turnOn();

    // Assert
    expect(api.prompts).toBe(0);
    expect(svc.state()).toBe('on');
  });

  it('is blocked and stores nothing when the prompt is denied', async () => {
    // Arrange
    const api = new FakeNotificationApi();
    api.promptAnswer = 'denied';
    const { svc } = setup(api);

    // Act
    await svc.turnOn();

    // Assert
    expect(svc.state()).toBe('blocked');
    expect(localStorage.getItem(NOTIFICATIONS_STORAGE_KEY)).toBeNull();
  });

  it('is blocked when the prompt is dismissed', async () => {
    // Arrange
    const api = new FakeNotificationApi();
    api.promptAnswer = 'default';
    const { svc } = setup(api);

    // Act
    await svc.turnOn();

    // Assert
    expect(svc.state()).toBe('blocked');
  });

  it('is blocked when the browser already denies notifications', () => {
    // Arrange
    const api = new FakeNotificationApi();
    api.permission = 'denied';

    // Act / Assert
    expect(setup(api).svc.state()).toBe('blocked');
  });

  it('reads a stored on with the permission granted as on', () => {
    // Arrange
    localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on');
    const api = new FakeNotificationApi();
    api.permission = 'granted';

    // Act / Assert
    expect(setup(api).svc.state()).toBe('on');
  });

  it('is blocked and sends nothing when a stored on lost its permission', () => {
    // Arrange
    localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on');
    const api = new FakeNotificationApi();
    const { svc } = setup(api);

    // Act
    const sent = svc.show(NOTICE);

    // Assert
    expect(svc.state()).toBe('blocked');
    expect(sent).toBe(false);
    expect(api.shown).toEqual([]);
  });

  it('notices a permission withdrawn while the page is open when the page regains focus', () => {
    // Arrange
    localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on');
    const api = new FakeNotificationApi();
    api.permission = 'granted';
    const { svc } = setup(api);

    // Act
    api.permission = 'denied';
    window.dispatchEvent(new Event('focus'));

    // Assert
    expect(svc.state()).toBe('blocked');
  });

  it('turns off and stores off', async () => {
    // Arrange
    const { svc } = setup();
    await svc.turnOn();

    // Act
    svc.turnOff();

    // Assert
    expect(svc.state()).toBe('off');
    expect(localStorage.getItem(NOTIFICATIONS_STORAGE_KEY)).toBe('off');
  });

  it('keeps the choice for the page when localStorage is unavailable', async () => {
    // Arrange
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new DOMException('denied', 'SecurityError');
    });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('denied', 'SecurityError');
    });
    const { svc } = setup();

    // Act
    await svc.turnOn();

    // Assert
    expect(svc.state()).toBe('on');
  });

  it('shows a notification with its title, body and tag while on', async () => {
    // Arrange
    const { svc, api } = setup();
    await svc.turnOn();

    // Act
    const sent = svc.show(NOTICE);

    // Assert
    expect(sent).toBe(true);
    expect(api!.shown.map((n) => [n.title, n.options.body, n.options.tag])).toEqual([
      ['#1 needs you: Checks red', 'Fix it', 'a:t'],
    ]);
  });

  it('sends nothing while off', () => {
    // Arrange
    const api = new FakeNotificationApi();
    api.permission = 'granted';
    const { svc } = setup(api);

    // Act / Assert
    expect(svc.show(NOTICE)).toBe(false);
    expect(api.shown).toEqual([]);
  });

  it('focuses the tab, closes the notification and runs the click action on a click', async () => {
    // Arrange
    const { svc, api } = setup();
    await svc.turnOn();
    const focus = vi.spyOn(window, 'focus').mockImplementation(() => {});
    const clicked = vi.fn();
    svc.show({ ...NOTICE, onClick: clicked });

    // Act
    api!.shown[0].onclick!(new Event('click'));

    // Assert
    expect(focus).toHaveBeenCalled();
    expect(api!.shown[0].closed).toBe(true);
    expect(clicked).toHaveBeenCalled();
  });

  it('becomes unsupported and stores off when the constructor throws', async () => {
    // Arrange
    const { svc, api } = setup();
    await svc.turnOn();
    api!.constructorThrows = true;

    // Act
    const sent = svc.show(NOTICE);

    // Assert
    expect(sent).toBe(false);
    expect(svc.state()).toBe('unsupported');
    expect(localStorage.getItem(NOTIFICATIONS_STORAGE_KEY)).toBe('off');
  });

  it('cannot be turned on once unsupported', async () => {
    // Arrange
    const { svc } = setup(null);

    // Act
    await svc.turnOn();

    // Assert
    expect(svc.state()).toBe('unsupported');
    expect(localStorage.getItem(NOTIFICATIONS_STORAGE_KEY)).toBeNull();
  });
});
