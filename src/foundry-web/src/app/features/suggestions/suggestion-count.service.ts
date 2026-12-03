import { Injectable, Signal, WritableSignal, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { catchError, map, merge, of, switchMap } from 'rxjs';
import { SuggestionSignalRService } from '../../core/services/suggestion-signalr.service';
import { SuggestionService } from './suggestion.service';

/**
 * The number of pending (open) suggestions, for the shell's nav badge. A hub message carries only a
 * suggestion's new state, so each update or reconnect refetches the count rather than adjusting it.
 */
@Injectable({ providedIn: 'root' })
export class SuggestionCountService {
  private readonly _suggestions = inject(SuggestionService);
  private readonly _hub = inject(SuggestionSignalRService);

  private readonly _pendingCount: WritableSignal<number | null> = signal(null);
  /** Null before the first count and after a failed fetch, so no stale number shows. */
  readonly pendingCount: Signal<number | null> = this._pendingCount.asReadonly();

  constructor() {
    merge(of(undefined), this._hub.updated, this._hub.reconnected)
      .pipe(
        switchMap(() =>
          this._suggestions.list({ states: ['open'], target: null, cursor: null, limit: 1 }).pipe(
            map((page): number | null => page.total),
            catchError(() => of(null)),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((count) => this._pendingCount.set(count));
  }
}
