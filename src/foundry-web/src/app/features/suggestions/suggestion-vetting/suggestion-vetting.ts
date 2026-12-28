import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  InputSignal,
  OutputEmitterRef,
  Signal,
  WritableSignal,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { Subscription } from 'rxjs';
import { extractErrorMessage } from '../../../core/http/extract-error-message';
import { SuggestionListItem, SuggestionVersionItem } from '../suggestion.model';
import { SuggestionService } from '../suggestion.service';
import { TranscriptLinkComponent } from '../transcript-link/transcript-link';

const RETRY_ERROR = 'Could not retry the vetting. Try again.';

/** An earlier version with the reason the vetter reworked it and that vetting run, both read from the next version. */
interface EarlierVersion {
  readonly version: SuggestionVersionItem;
  readonly reworkReason: string | null;
  readonly reworkRunId: string | null;
}

/** Whether a row has anything to show beneath it here. */
export function hasVettingDetails(item: SuggestionListItem): boolean {
  return item.vettingFailure !== null || isVetterDismissal(item) || item.versions.length > 1;
}

// Only a role run's verdict records a run on the change into Dismissed, and only vetting dismisses.
function isVetterDismissal(item: SuggestionListItem): boolean {
  return item.state === 'dismissed' && item.stateWorkerRunId !== null;
}

/**
 * The vetting details beneath a suggestion row: a failed vetting with its reason and Retry, a vetter's dismissal with
 * its run, and the earlier versions of a reworked suggestion. The row itself is a button, so these interactive parts
 * live here, outside it. Every text field is model-written and is rendered by interpolation only.
 */
@Component({
  selector: 'fd-suggestion-vetting',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranscriptLinkComponent],
  template: `
    @let i = item();
    @if (i.vettingFailure; as failure) {
      <div class="suggestion-vetting__failure">
        <span class="suggestion-vetting__failure-label">Vetting failed</span>
        <span class="suggestion-vetting__failure-reason">{{ failure }}</span>
        <button
          type="button"
          class="suggestion-vetting__button"
          [disabled]="retrying()"
          [attr.aria-label]="'Retry vetting of ' + i.title"
          (click)="retry()"
        >
          Retry
        </button>
        @if (retryError(); as error) {
          <span class="suggestion-vetting__error" role="alert">{{ error }}</span>
        }
      </div>
    }
    @if (vetterDismissal()) {
      <p class="suggestion-vetting__dismissal">
        <span class="suggestion-vetting__dismissal-reason">Dismissed by vetting: {{ i.stateReason }}</span>
        <fd-transcript-link [workerRunId]="i.stateWorkerRunId!" runRole="vetting" />
      </p>
    }
    @if (earlier().length > 0) {
      <details class="suggestion-vetting__versions">
        <summary class="suggestion-vetting__summary">Earlier versions ({{ earlier().length }})</summary>
        <ol class="suggestion-vetting__version-list">
          @for (entry of earlier(); track entry.version.round) {
            <li class="suggestion-vetting__version">
              <span class="suggestion-vetting__version-round">Version {{ entry.version.round + 1 }}</span>
              <span class="suggestion-vetting__version-title">{{ entry.version.title }}</span>
              <span class="suggestion-vetting__version-summary">{{ entry.version.summary }}</span>
              @if (entry.reworkReason; as reason) {
                <span class="suggestion-vetting__version-reason">Reworked: {{ reason }}</span>
              }
              @if (entry.reworkRunId; as runId) {
                <fd-transcript-link [workerRunId]="runId" runRole="vetting" />
              }
            </li>
          }
        </ol>
      </details>
    }
  `,
  styleUrl: './suggestion-vetting.scss',
})
export class SuggestionVettingComponent {
  readonly item: InputSignal<SuggestionListItem> = input.required<SuggestionListItem>();
  /** The suggestion as a retry left it; the page updates its row. */
  readonly changed: OutputEmitterRef<SuggestionListItem> = output<SuggestionListItem>();

  private readonly _service = inject(SuggestionService);
  private _retry: Subscription | null = null;

  protected readonly retrying: WritableSignal<boolean> = signal(false);
  protected readonly retryError: WritableSignal<string | null> = signal(null);

  protected readonly vetterDismissal: Signal<boolean> = computed(() => isVetterDismissal(this.item()));

  protected readonly earlier: Signal<readonly EarlierVersion[]> = computed(() => {
    const versions = [...this.item().versions].sort((a, b) => a.round - b.round);
    return versions.slice(0, -1).map((version, index) => ({
      version,
      reworkReason: versions[index + 1].vetterReason,
      reworkRunId: versions[index + 1].vettingRunId,
    }));
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => this._retry?.unsubscribe());
  }

  protected retry(): void {
    this.retrying.set(true);
    this.retryError.set(null);
    this._retry?.unsubscribe();
    this._retry = this._service.retryVetting(this.item().id).subscribe({
      next: (item) => {
        this.retrying.set(false);
        this.changed.emit(item);
      },
      error: (err: HttpErrorResponse) => {
        this.retrying.set(false);
        this.retryError.set(extractErrorMessage(err) ?? RETRY_ERROR);
      },
    });
  }
}
