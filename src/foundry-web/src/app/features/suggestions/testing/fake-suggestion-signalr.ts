import { Provider, WritableSignal, signal } from '@angular/core';
import { Subject } from 'rxjs';
import { ConnectionStatus } from '../../../core/services/hub-connection';
import { SuggestionSignalRService } from '../../../core/services/suggestion-signalr.service';
import { SuggestionListItem } from '../suggestion.model';

/** Stands in for the suggestions hub so a spec pushes updates and connection changes by hand. */
export class FakeSuggestionSignalR {
  readonly connectionStatus: WritableSignal<ConnectionStatus> = signal('connected');
  readonly updated = new Subject<SuggestionListItem>();
  readonly reconnected = new Subject<void>();
}

export function provideFakeSuggestionSignalR(fake: FakeSuggestionSignalR): Provider {
  return { provide: SuggestionSignalRService, useValue: fake };
}
