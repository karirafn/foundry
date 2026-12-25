import { ChangeDetectionStrategy, Component, Signal, WritableSignal, computed, effect, inject, signal, untracked } from '@angular/core';
import { IsActiveMatchOptions, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { SystemBannerComponent } from '../shared/components/system-banner/system-banner';
import { ForgeOverlayComponent } from '../shared/components/forge-overlay/forge-overlay';
import { ToastHostComponent } from '../shared/components/toast-host/toast-host';
import { AccountChipComponent } from '../shared/components/account-chip/account-chip';
import { UsageWidgetComponent } from '../shared/components/usage-widget/usage-widget';
import { AgentsChipComponent, agentsWorkingText } from '../shared/components/agents-chip/agents-chip';
import { ConnectionGateService } from '../core/services/connection-gate.service';
import { WorkerSignalRService } from '../core/services/worker-signalr.service';
import { SettingsService } from '../core/services/settings.service';
import { AccountService } from '../features/settings/accounts/account.service';
import { SuggestionCountService } from '../features/suggestions/suggestion-count.service';

function pendingSuggestionsText(count: number): string {
  return count === 1 ? '1 pending suggestion' : `${count} pending suggestions`;
}

function isSuggestionsUrl(url: string): boolean {
  const path = url.split(/[?#]/)[0];
  return path === '/suggestions' || path.startsWith('/suggestions/');
}

@Component({
  selector: 'fd-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, SystemBannerComponent, ForgeOverlayComponent, ToastHostComponent, AccountChipComponent, UsageWidgetComponent, AgentsChipComponent],
  templateUrl: './shell.html',
  styleUrl: './shell.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
/**
 * The dashboard around every page but sign-in: header, banners, overlay and the live connections. It is a layout
 * route, so the sign-in page never creates it and opens no hub connection.
 */
export class ShellComponent {
  /**
   * Board and History are active only on their own lists, so neither lights up on an issue's page
   * under `/issues/:id`.
   */
  protected readonly listMatch: IsActiveMatchOptions = {
    paths: 'exact',
    queryParams: 'ignored',
    matrixParams: 'ignored',
    fragment: 'ignored',
  };

  private readonly _settingsService = inject(SettingsService);
  private readonly _accountService = inject(AccountService);
  private readonly _workerSignalR = inject(WorkerSignalRService);
  private readonly _gate = inject(ConnectionGateService);
  private readonly _suggestionCount = inject(SuggestionCountService);
  private readonly _router = inject(Router);

  readonly overlayBlocking: Signal<boolean> = this._settingsService.isColdBuildBlocking;

  /** The pending count while there is one to show; a badge earns attention only when non-zero. */
  protected readonly pendingSuggestions: Signal<number | null> = computed(() => {
    const count = this._suggestionCount.pendingCount();
    return count !== null && count > 0 ? count : null;
  });

  // The shell's single polite announcer: the latest of the account announcement and the
  // active-agents count change or the pending-suggestions rise wins.
  private readonly _srAnnouncementSignal: WritableSignal<string> = signal('');
  protected readonly srAnnouncement: Signal<string> = this._srAnnouncementSignal.asReadonly();
  private _previousAgentCount: number | null = null;
  private _previousPendingCount: number | null = null;

  constructor() {
    effect(() => {
      const announcement = this._accountService.srAnnouncement();
      untracked(() => this._srAnnouncementSignal.set(announcement));
    });

    // Announce agent-count step changes only — never the initial count — so page loads stay quiet.
    // While the gate is up the count is a placeholder, and the gate announces the reconnect itself.
    effect(() => {
      const count = this._workerSignalR.activeAgentCount();
      const gated = this._gate.up();
      const previous = this._previousAgentCount;
      this._previousAgentCount = count;
      if (!gated && previous !== null && previous !== count) {
        untracked(() => this._srAnnouncementSignal.set(agentsWorkingText(count)));
      }
    });

    // Announce only a rise from a known count: decreases come from the operator's own dismiss or
    // file action, which the page and sheet announce. The Suggestions page announces each new
    // suggestion by name, so the shell stays quiet there.
    effect(() => {
      const count = this._suggestionCount.pendingCount();
      const previous = this._previousPendingCount;
      this._previousPendingCount = count;
      if (count === null || previous === null || count <= previous) {
        return;
      }
      untracked(() => {
        if (!isSuggestionsUrl(this._router.url)) {
          this._srAnnouncementSignal.set(pendingSuggestionsText(count));
        }
      });
    });
  }
}
