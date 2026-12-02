import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  InputSignal,
  OutputEmitterRef,
  Signal,
  WritableSignal,
  computed,
  effect,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { DISMISS_REASON_MAX } from '../suggestion.model';
import { syncModalDialog } from '../modal-dialog';

let nextId = 0;

/**
 * Asks why a suggestion is dismissed (1–300 characters, trimmed) before the parent posts it. It stays
 * open while the request is in flight and shows the server's error. The parent owns `open`.
 */
@Component({
  selector: 'fd-dismiss-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dialog
      #dialog
      class="suggestion-dialog"
      [attr.aria-labelledby]="titleId"
      (cancel)="onCancel($event)"
    >
      <form class="suggestion-dialog__form" novalidate (submit)="submit($event)">
        <h2 class="suggestion-dialog__title" [id]="titleId">Dismiss suggestion</h2>
        <p class="suggestion-dialog__message">{{ suggestionTitle() }}</p>

        <div class="suggestion-dialog__field">
          <label class="suggestion-dialog__label" [for]="reasonId">Reason (required)</label>
          <textarea
            class="suggestion-dialog__textarea"
            rows="4"
            required
            [id]="reasonId"
            [attr.maxlength]="reasonMax"
            [value]="reason()"
            [readOnly]="submitting()"
            [attr.aria-invalid]="showReasonError() ? 'true' : null"
            [attr.aria-describedby]="hintId + ' ' + reasonErrorId"
            (input)="reason.set($any($event.target).value)"
          ></textarea>
          <span class="suggestion-dialog__hint" [id]="hintId"
            >Why this suggestion should not be acted on. {{ trimmedLength() }} /
            {{ reasonMax }} characters.</span
          >
          <span class="suggestion-dialog__error" [id]="reasonErrorId">{{
            showReasonError() ? reasonError() : ''
          }}</span>
        </div>

        <p class="suggestion-dialog__error" role="alert">{{ error() ?? '' }}</p>

        <div class="suggestion-dialog__actions">
          <button type="button" class="suggestion-dialog__button" (click)="cancel()">Cancel</button>
          <button
            type="submit"
            class="suggestion-dialog__button suggestion-dialog__button--destructive"
            [disabled]="submitting()"
          >
            {{ submitting() ? 'Dismissing…' : 'Dismiss' }}
          </button>
        </div>
      </form>
    </dialog>
  `,
  styleUrl: './dismiss-dialog.scss',
})
export class DismissDialogComponent {
  readonly open: InputSignal<boolean> = input<boolean>(false);
  readonly suggestionTitle: InputSignal<string> = input<string>('');
  readonly submitting: InputSignal<boolean> = input<boolean>(false);
  /** The problem detail of a rejected request. */
  readonly error: InputSignal<string | null> = input<string | null>(null);

  /** The trimmed reason. */
  readonly confirmed: OutputEmitterRef<string> = output<string>();
  readonly dismissed: OutputEmitterRef<void> = output<void>();

  private readonly _id = nextId++;
  protected readonly titleId = `fd-dismiss-title-${this._id}`;
  protected readonly reasonId = `fd-dismiss-reason-${this._id}`;
  protected readonly hintId = `fd-dismiss-reason-hint-${this._id}`;
  protected readonly reasonErrorId = `fd-dismiss-reason-error-${this._id}`;
  protected readonly reasonMax = DISMISS_REASON_MAX;

  protected readonly reason: WritableSignal<string> = signal('');
  /** The error shows once a submit was attempted, not while the operator is still typing. */
  private readonly _attempted: WritableSignal<boolean> = signal(false);

  protected readonly trimmedLength: Signal<number> = computed(() => this.reason().trim().length);

  protected readonly reasonError: Signal<string | null> = computed(() => {
    const length = this.trimmedLength();
    if (length === 0) {
      return 'Enter a reason.';
    }
    return length > DISMISS_REASON_MAX
      ? `Keep the reason within ${DISMISS_REASON_MAX} characters.`
      : null;
  });

  protected readonly showReasonError: Signal<boolean> = computed(
    () => this._attempted() && this.reasonError() !== null,
  );

  private readonly _dialog: Signal<ElementRef<HTMLDialogElement>> =
    viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  constructor() {
    effect(() => {
      const open = this.open();
      if (open) {
        this.reason.set('');
        this._attempted.set(false);
      }
      syncModalDialog(this._dialog().nativeElement, open);
    });
  }

  protected submit(event: Event): void {
    event.preventDefault();
    if (this.submitting()) {
      return;
    }
    this._attempted.set(true);
    if (this.reasonError() !== null) {
      return;
    }
    this.confirmed.emit(this.reason().trim());
  }

  protected cancel(): void {
    this.dismissed.emit();
  }

  /** Escape: the parent drives the state; a request in flight keeps the dialog open. */
  protected onCancel(event: Event): void {
    event.preventDefault();
    if (!this.submitting()) {
      this.dismissed.emit();
    }
  }
}
