import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  InputSignal,
  Injector,
  OutputEmitterRef,
  Signal,
  WritableSignal,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { LoadErrorComponent } from '../../../shared/components/load-error/load-error';
import { SkeletonComponent } from '../../../shared/components/skeleton/skeleton';
import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription } from 'rxjs';
import { extractErrorMessage } from '../../../core/http/extract-error-message';
import { SuggestionSignalRService } from '../../../core/services/suggestion-signalr.service';
import { SafeHrefPipe } from '../../../shared/pipes/safe-href.pipe';
import { TranscriptLinkComponent } from '../transcript-link/transcript-link';
import { DismissDialogComponent } from '../dismiss-dialog/dismiss-dialog';
import { IssuePreviewDialogComponent } from '../issue-preview-dialog/issue-preview-dialog';
import {
  CONFIDENCE_LABELS,
  IssueDraft,
  IssueFiling,
  OUTCOME_LABELS,
  ROLE_LABELS,
  SuggestionDetail,
  SuggestionListItem,
  TYPE_LABELS,
  formatFigure,
  stateLabel,
} from '../suggestion.model';
import { SuggestionService } from '../suggestion.service';

export const SUGGESTION_SHEET_TITLE_ID = 'suggestion-sheet-title';

const LOAD_ERROR = "Couldn't load the suggestion.";
const PREVIEW_ERROR = 'Failed to prepare the issue preview.';
const CREATE_ERROR = 'Failed to create the issue.';
const DISMISS_ERROR = 'Failed to dismiss the suggestion.';
const NOT_OPEN_ERROR = 'This suggestion is no longer open.';
const FILING_IN_PROGRESS: ReadonlySet<string> = new Set([
  'requested',
  'filed',
  'filed_without_trigger_label',
]);

/**
 * One suggestion's detail, rendered inside `fd-side-sheet`: its facts, the role's reasoning, the cited
 * metric snapshots, its sightings and measurement, the filing of its issue, and — while it is open —
 * the Create issue and Dismiss actions. A `SuggestionUpdated` for it refetches the detail and the
 * filing in place, without moving focus. Every model-written field renders by interpolation only.
 */
@Component({
  selector: 'fd-suggestion-sheet',
  imports: [LoadErrorComponent, SkeletonComponent, DatePipe, SafeHrefPipe, IssuePreviewDialogComponent, DismissDialogComponent, TranscriptLinkComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './suggestion-sheet.html',
  styleUrl: './suggestion-sheet.scss',
})
export class SuggestionSheetComponent {
  readonly suggestionId: InputSignal<string> = input.required<string>();
  /** The list item the page holds, so the header shows before the detail loads. */
  readonly summary: InputSignal<SuggestionListItem | null> = input<SuggestionListItem | null>(null);
  /** The suggestion changed through an action here (a dismissal); the page updates its row. */
  readonly changed: OutputEmitterRef<SuggestionListItem> = output<SuggestionListItem>();

  private readonly _service = inject(SuggestionService);
  private readonly _signalR = inject(SuggestionSignalRService);
  private readonly _host: HTMLElement = inject(ElementRef<HTMLElement>).nativeElement;
  private readonly _injector = inject(Injector);

  protected readonly titleId = SUGGESTION_SHEET_TITLE_ID;
  protected readonly stateLabel = stateLabel;
  protected readonly typeLabels = TYPE_LABELS;
  protected readonly confidenceLabels = CONFIDENCE_LABELS;
  protected readonly roleLabels = ROLE_LABELS;
  protected readonly outcomeLabels = OUTCOME_LABELS;
  protected readonly figure = formatFigure;

  private readonly _detail: WritableSignal<SuggestionDetail | null> = signal(null);
  /** The loaded detail of this sheet's suggestion, or null while it loads. */
  protected readonly detail: Signal<SuggestionDetail | null> = computed(() => {
    const detail = this._detail();
    return detail?.id === this.suggestionId() ? detail : null;
  });
  protected readonly loadError: WritableSignal<string | null> = signal(null);
  protected readonly missing: WritableSignal<boolean> = signal(false);

  /** What the header names: the detail, else the page's list item. */
  protected readonly heading: Signal<SuggestionListItem | null> = computed(() => {
    const summary = this.summary();
    return this.detail() ?? (summary?.id === this.suggestionId() ? summary : null);
  });

  protected readonly filing: WritableSignal<IssueFiling | null> = signal(null);

  protected readonly previewLoading: WritableSignal<boolean> = signal(false);
  protected readonly previewDraft: WritableSignal<IssueDraft | null> = signal(null);
  protected readonly previewOpen: WritableSignal<boolean> = signal(false);
  protected readonly creating: WritableSignal<boolean> = signal(false);
  protected readonly createError: WritableSignal<string | null> = signal(null);
  /** An action failure outside a dialog (the preview could not be prepared). */
  protected readonly actionError: WritableSignal<string | null> = signal(null);

  protected readonly dismissOpen: WritableSignal<boolean> = signal(false);
  protected readonly dismissing: WritableSignal<boolean> = signal(false);
  protected readonly dismissError: WritableSignal<string | null> = signal(null);

  protected readonly isOpen: Signal<boolean> = computed(() => this.heading()?.state === 'open');

  protected readonly createDisabled: Signal<boolean> = computed(
    () =>
      this.previewLoading() ||
      this.creating() ||
      this.dismissing() ||
      FILING_IN_PROGRESS.has(this.filing()?.status ?? ''),
  );

  private _detailSub: Subscription | null = null;
  private _filingSub: Subscription | null = null;
  private _actionSub: Subscription | null = null;

  constructor() {
    let previous: string | null = null;
    effect(() => {
      const id = this.suggestionId();
      untracked(() => {
        this._reset();
        this._loadDetail(id);
        this._loadFiling(id);
        // The side sheet focuses the heading on open; a swap to another suggestion does it here.
        if (previous !== null && previous !== id) {
          this._focus(`#${SUGGESTION_SHEET_TITLE_ID}`);
        }
      });
      previous = id;
    });

    this._signalR.updated.pipe(takeUntilDestroyed()).subscribe((item) => {
      if (item.id === this.suggestionId()) {
        this._refresh();
      }
    });
    this._signalR.reconnected.pipe(takeUntilDestroyed()).subscribe(() => this._refresh());

    inject(DestroyRef).onDestroy(() => {
      this._detailSub?.unsubscribe();
      this._filingSub?.unsubscribe();
      this._actionSub?.unsubscribe();
    });
  }

  protected retry(): void {
    this._loadDetail(this.suggestionId());
  }

  protected requestIssue(): void {
    if (this.createDisabled()) {
      return;
    }
    const id = this.suggestionId();
    this.actionError.set(null);
    this.previewLoading.set(true);
    this._actionSub?.unsubscribe();
    this._actionSub = this._service.issuePreview(id).subscribe({
      next: (draft) => {
        this.previewLoading.set(false);
        this.previewDraft.set(draft);
        this.createError.set(null);
        this.previewOpen.set(true);
      },
      error: (err: HttpErrorResponse) => {
        this.previewLoading.set(false);
        this.actionError.set(extractErrorMessage(err) ?? PREVIEW_ERROR);
      },
    });
  }

  protected confirmIssue(draft: IssueDraft): void {
    const id = this.suggestionId();
    this.creating.set(true);
    this.createError.set(null);
    this._actionSub?.unsubscribe();
    this._actionSub = this._service.createIssue(id, draft).subscribe({
      next: () => {
        this.creating.set(false);
        this.previewOpen.set(false);
        this.filing.set({
          status: 'requested',
          issueNumber: null,
          issueUrl: null,
          message: null,
          reason: null,
        });
        this._loadFiling(id);
        // The Create issue button is now disabled and cannot hold focus; the filing status takes it.
        this._focus('.suggestion-sheet__filing');
      },
      error: (err: HttpErrorResponse) => {
        this.creating.set(false);
        this.createError.set(extractErrorMessage(err) ?? CREATE_ERROR);
      },
    });
  }

  protected cancelIssue(): void {
    this.previewOpen.set(false);
  }

  protected requestDismiss(): void {
    this.dismissError.set(null);
    this.dismissOpen.set(true);
  }

  protected confirmDismiss(reason: string): void {
    const id = this.suggestionId();
    this.dismissing.set(true);
    this.dismissError.set(null);
    this._actionSub?.unsubscribe();
    this._actionSub = this._service.dismiss(id, reason).subscribe({
      next: (item) => {
        this.dismissing.set(false);
        this.dismissOpen.set(false);
        this.changed.emit(item);
        this._loadDetail(id);
        // The actions leave with the open state, so the heading takes focus.
        this._focus(`#${SUGGESTION_SHEET_TITLE_ID}`);
      },
      error: (err: HttpErrorResponse) => {
        this.dismissing.set(false);
        this.dismissError.set(
          extractErrorMessage(err) ?? (err.status === 409 ? NOT_OPEN_ERROR : DISMISS_ERROR),
        );
        if (err.status === 409) {
          this._loadDetail(id);
        }
      },
    });
  }

  protected cancelDismiss(): void {
    this.dismissOpen.set(false);
  }

  private _refresh(): void {
    const id = this.suggestionId();
    this._loadDetail(id);
    this._loadFiling(id);
  }

  private _reset(): void {
    this._actionSub?.unsubscribe();
    this.loadError.set(null);
    this.missing.set(false);
    this.filing.set(null);
    this.previewLoading.set(false);
    this.previewDraft.set(null);
    this.previewOpen.set(false);
    this.creating.set(false);
    this.createError.set(null);
    this.actionError.set(null);
    this.dismissOpen.set(false);
    this.dismissing.set(false);
    this.dismissError.set(null);
  }

  // Keeps the detail on screen while it refetches, so a live update never blanks the sheet.
  private _loadDetail(id: string): void {
    this._detailSub?.unsubscribe();
    this._detailSub = this._service.detail(id).subscribe({
      next: (detail) => {
        this._detail.set(detail);
        this.loadError.set(null);
        this.missing.set(false);
      },
      error: (err: HttpErrorResponse) => {
        this.missing.set(err.status === 404);
        this.loadError.set(LOAD_ERROR);
      },
    });
  }

  private _loadFiling(id: string): void {
    this._filingSub?.unsubscribe();
    this._filingSub = this._service.filingStatus(id).subscribe({
      next: (filing) => this.filing.set(filing),
      // The last known filing stays; the next update or reconnect fetches it again.
      error: () => undefined,
    });
  }

  private _focus(selector: string): void {
    afterNextRender(() => this._host.querySelector<HTMLElement>(selector)?.focus(), {
      injector: this._injector,
    });
  }
}
