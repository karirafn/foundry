import { ChangeDetectionStrategy, Component, Signal, computed, inject } from '@angular/core';
import { BrowserNotificationsService } from '../../../core/services/browser-notifications.service';

/**
 * Whether this browser notifies the operator when an issue needs them. The choice takes effect at once and is kept
 * in this browser, so the page has no Save button and no unsaved changes.
 */
@Component({
  selector: 'fd-settings-notifications',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="general-settings">
      <section class="general-settings__section">
        <h2 class="general-settings__section-title">Notifications</h2>
        <p class="general-settings__section-description">
          Applies to this browser. Notifications show while Foundry is open in a background tab.
        </p>

        <div class="general-settings__form">
          <label class="general-settings__checkbox-label" for="notifyNeedsYou">
            <input
              type="checkbox"
              role="switch"
              id="notifyNeedsYou"
              [checked]="state() === 'on'"
              [disabled]="state() === 'unsupported'"
              (change)="toggle($event)"
              aria-describedby="notifications-notice"
            />
            Notify me when an issue needs me
          </label>
          <div id="notifications-notice" role="status">
            @if (notice(); as text) {
              <p class="general-settings__callout general-settings__callout--warning">
                <span class="general-settings__callout-icon" aria-hidden="true">⚠</span>
                <span>{{ text }}</span>
              </p>
            }
          </div>
        </div>
      </section>
    </div>
  `,
  styleUrl: './settings-notifications.scss',
})
export class SettingsNotificationsComponent {
  private readonly _notifications = inject(BrowserNotificationsService);

  protected readonly state = this._notifications.state;

  protected readonly notice: Signal<string | null> = computed(() => {
    switch (this.state()) {
      case 'unsupported':
        return "This browser can't show notifications here. They need HTTPS or localhost.";
      case 'blocked':
        return "Your browser blocks notifications for Foundry. Allow them in the browser's site settings, then turn this on.";
      default:
        return null;
    }
  });

  protected async toggle(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    if (input.checked) {
      await this._notifications.turnOn();
    } else {
      this._notifications.turnOff();
    }
    // A refused prompt leaves the state off, as it was, so the binding alone would not uncheck the box.
    input.checked = this.state() === 'on';
  }
}
