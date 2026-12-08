import { Injectable, Signal, inject } from '@angular/core';
import { Observable, Subject } from 'rxjs';
import type { LastAudit } from '../../features/suggestions/audit-strip/audit-schedule.model';
import type { SuggestionListItem } from '../../features/suggestions/suggestion.model';
import { ConnectionStatus, HubConnections, SharedHubConnection } from './hub-connection';

export type { ConnectionStatus } from './hub-connection';

/**
 * The suggestions hub (`/hubs/suggestions`): each `SuggestionUpdated` carries the suggestion's new
 * list item, and each `AuditUpdated` the audit's new snapshot. The hub is not gated, so its consumers show their own stale notice while it is down.
 */
@Injectable({ providedIn: 'root' })
export class SuggestionSignalRService {
  private readonly _connection: SharedHubConnection = inject(HubConnections).get('suggestions');

  readonly connectionStatus: Signal<ConnectionStatus> = this._connection.status;

  private readonly _updated = new Subject<SuggestionListItem>();
  readonly updated: Observable<SuggestionListItem> = this._updated.asObservable();

  private readonly _auditUpdated = new Subject<LastAudit>();
  readonly auditUpdated: Observable<LastAudit> = this._auditUpdated.asObservable();

  private readonly _reconnected = new Subject<void>();
  /** Fires on a connect after time without one: updates may have been missed, so refetch. */
  readonly reconnected: Observable<void> = this._reconnected.asObservable();

  constructor() {
    this._connection.on('SuggestionUpdated', (item: SuggestionListItem) =>
      this._updated.next(item),
    );
    this._connection.on('AuditUpdated', (audit: LastAudit) => this._auditUpdated.next(audit));
    this._connection.onConnected(() => this._reconnected.next());
    this._connection.start().catch(() => {
      // The status reads 'reconnecting' and the connection retries; the page shows the list may be stale.
    });
  }
}
