import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { RouterStateSnapshot } from '@angular/router';
import { SettingsTitleStrategy } from './settings-title-strategy';

function buildSnapshot(url = '/settings/dispatch'): RouterStateSnapshot {
  return {
    url,
    root: {},
  } as unknown as RouterStateSnapshot;
}

describe('SettingsTitleStrategy', () => {
  let strategy: SettingsTitleStrategy;
  let titleService: Title;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [SettingsTitleStrategy, Title],
    });
    strategy = TestBed.inject(SettingsTitleStrategy);
    titleService = TestBed.inject(Title);
  });

  // Cycle 1: composes "Dispatch — Foundry Settings" when buildTitle returns "Dispatch"
  it('should set document title to "Dispatch — Foundry Settings" when route title is "Dispatch"', () => {
    // Arrange
    const snapshot = buildSnapshot();
    vi.spyOn(strategy, 'buildTitle').mockReturnValue('Dispatch');
    vi.spyOn(titleService, 'setTitle');

    // Act
    strategy.updateTitle(snapshot);

    // Assert
    expect(titleService.setTitle).toHaveBeenCalledWith('Dispatch — Foundry Settings');
  });

  // Cycle 2: leaves document title unchanged when no route title
  it('should not update document title when buildTitle returns undefined', () => {
    // Arrange
    const snapshot = buildSnapshot();
    vi.spyOn(strategy, 'buildTitle').mockReturnValue(undefined);
    vi.spyOn(titleService, 'setTitle');

    // Act
    strategy.updateTitle(snapshot);

    // Assert
    expect(titleService.setTitle).not.toHaveBeenCalled();
  });

  // Cycle 3: suffix is exactly " — Foundry Settings" (em dash U+2014)
  it('should append exactly " — Foundry Settings" suffix to the page title', () => {
    // Arrange
    const snapshot = buildSnapshot();
    vi.spyOn(strategy, 'buildTitle').mockReturnValue('Prompts');
    vi.spyOn(titleService, 'setTitle');

    // Act
    strategy.updateTitle(snapshot);

    // Assert
    const called = (titleService.setTitle as ReturnType<typeof vi.spyOn>).mock.calls[0][0] as string;
    expect(called.endsWith(' — Foundry Settings')).toBe(true);
  });

  it('uses the plain Foundry suffix outside settings', () => {
    // Arrange
    const snapshot = buildSnapshot('/');
    vi.spyOn(strategy, 'buildTitle').mockReturnValue('Board');
    vi.spyOn(titleService, 'setTitle');

    // Act
    strategy.updateTitle(snapshot);

    // Assert
    expect(titleService.setTitle).toHaveBeenCalledWith('Board — Foundry');
  });

  it('does not read a path that merely starts with "settings" as a settings page', () => {
    // Arrange
    const snapshot = buildSnapshot('/settingsx');
    vi.spyOn(strategy, 'buildTitle').mockReturnValue('Other');
    vi.spyOn(titleService, 'setTitle');

    // Act
    strategy.updateTitle(snapshot);

    // Assert
    expect(titleService.setTitle).toHaveBeenCalledWith('Other — Foundry');
  });

  it('keeps the settings suffix for the settings root', () => {
    // Arrange
    const snapshot = buildSnapshot('/settings');
    vi.spyOn(strategy, 'buildTitle').mockReturnValue('Settings');
    vi.spyOn(titleService, 'setTitle');

    // Act
    strategy.updateTitle(snapshot);

    // Assert
    expect(titleService.setTitle).toHaveBeenCalledWith('Settings — Foundry Settings');
  });

  describe('needs-you count', () => {
    it('prefixes the page title with a positive count', () => {
      // Arrange
      vi.spyOn(strategy, 'buildTitle').mockReturnValue('Board');
      strategy.updateTitle(buildSnapshot('/'));
      vi.spyOn(titleService, 'setTitle');

      // Act
      strategy.setNeedsYouCount(6);

      // Assert
      expect(titleService.setTitle).toHaveBeenCalledWith('(6) Board — Foundry');
    });

    it('prefixes a settings title', () => {
      // Arrange
      vi.spyOn(strategy, 'buildTitle').mockReturnValue('Dispatch');
      strategy.setNeedsYouCount(6);
      vi.spyOn(titleService, 'setTitle');

      // Act
      strategy.updateTitle(buildSnapshot());

      // Assert
      expect(titleService.setTitle).toHaveBeenCalledWith('(6) Dispatch — Foundry Settings');
    });

    it('shows a count above 99 in full', () => {
      // Arrange
      vi.spyOn(strategy, 'buildTitle').mockReturnValue('Board');
      strategy.updateTitle(buildSnapshot('/'));
      vi.spyOn(titleService, 'setTitle');

      // Act
      strategy.setNeedsYouCount(120);

      // Assert
      expect(titleService.setTitle).toHaveBeenCalledWith('(120) Board — Foundry');
    });

    it.each([0, null])('shows no prefix for %s', (count) => {
      // Arrange
      vi.spyOn(strategy, 'buildTitle').mockReturnValue('Board');
      strategy.updateTitle(buildSnapshot('/'));
      strategy.setNeedsYouCount(3);
      vi.spyOn(titleService, 'setTitle');

      // Act
      strategy.setNeedsYouCount(count);

      // Assert
      expect(titleService.setTitle).toHaveBeenCalledWith('Board — Foundry');
    });

    it('keeps the last title with the current prefix when a page has no title', () => {
      // Arrange
      const build = vi.spyOn(strategy, 'buildTitle').mockReturnValue('Board');
      strategy.updateTitle(buildSnapshot('/'));
      build.mockReturnValue(undefined);
      strategy.updateTitle(buildSnapshot('/other'));
      vi.spyOn(titleService, 'setTitle');

      // Act
      strategy.setNeedsYouCount(2);

      // Assert
      expect(titleService.setTitle).toHaveBeenCalledWith('(2) Board — Foundry');
    });

    it('does not touch the document title before any page title exists', () => {
      // Arrange
      vi.spyOn(titleService, 'setTitle');

      // Act
      strategy.setNeedsYouCount(4);

      // Assert
      expect(titleService.setTitle).not.toHaveBeenCalled();
    });
  });
});
