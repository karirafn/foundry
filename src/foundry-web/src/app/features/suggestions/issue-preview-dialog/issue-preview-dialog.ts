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
  untracked,
  viewChild,
} from '@angular/core';
import { ISSUE_BODY_MAX, ISSUE_TITLE_MAX, IssueDraft } from '../suggestion.model';
import { syncModalDialog } from '../modal-dialog';

let nextId = 0;

/**
 * The issue Foundry would file for a suggestion, editable before the operator confirms. It stays
 * open while the request is in flight and shows the server's error, so a rejected draft is not lost.
 * The parent owns `open` and closes it on success or `dismissed`.
 */
@Component({
  selector: 'fd-issue-preview-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dialog
      #dialog
      class="suggestion-dialog"
      [attr.aria-labelledby]="titleId"
      (cancel)="onCancel($event)"
    >
      <form class="suggestion-dialog__form" novalidate (submit)="submit($event)">
        <h2 class="suggestion-dialog__title" [id]="titleId">Create issue</h2>
        <p class="suggestion-dialog__message">
          Review the issue Foundry will file for this suggestion. The text was drafted from the
          role's reasoning; edit it as needed.
        </p>

        <div class="suggestion-dialog__field">
          <label class="suggestion-dialog__label" [for]="titleInputId">Title</label>
          <input
            class="suggestion-dialog__input"
            type="text"
            [id]="titleInputId"
            [attr.maxlength]="titleMax"
            [value]="title()"
            [readOnly]="submitting()"
            [attr.aria-invalid]="titleError() !== null ? 'true' : null"
            [attr.aria-describedby]="titleErrorId"
            (input)="title.set($any($event.target).value)"
          />
          <span class="suggestion-dialog__error" [id]="titleErrorId">{{ titleError() ?? '' }}</span>
        </div>

        <div class="suggestion-dialog__field">
          <label class="suggestion-dialog__label" [for]="bodyInputId">Body</label>
          <textarea
            class="suggestion-dialog__textarea"
            rows="14"
            [id]="bodyInputId"
            [attr.maxlength]="bodyMax"
            [value]="body()"
            [readOnly]="submitting()"
            [attr.aria-describedby]="bodyHintId"
            (input)="body.set($any($event.target).value)"
          ></textarea>
          <span class="suggestion-dialog__hint" [id]="bodyHintId"
            >{{ body().length }} / {{ bodyMax }} characters</span
          >
        </div>

        <p class="suggestion-dialog__error" role="alert">{{ error() ?? '' }}</p>

        <div class="suggestion-dialog__actions">
          <button type="button" class="suggestion-dialog__button" (click)="cancel()">Cancel</button>
          <button
            type="submit"
            class="suggestion-dialog__button suggestion-dialog__button--primary"
            [disabled]="submitting() || !valid()"
          >
            {{ submitting() ? 'Creating…' : 'Create issue' }}
          </button>
        </div>
      </form>
    </dialog>
  `,
  styleUrl: './issue-preview-dialog.scss',
})
export class IssuePreviewDialogComponent {
  readonly open: InputSignal<boolean> = input<boolean>(false);
  /** The server's preview; it seeds the fields each time the dialog opens. */
  readonly draft: InputSignal<IssueDraft | null> = input<IssueDraft | null>(null);
  readonly submitting: InputSignal<boolean> = input<boolean>(false);
  /** The problem detail of a rejected request. */
  readonly error: InputSignal<string | null> = input<string | null>(null);

  readonly confirmed: OutputEmitterRef<IssueDraft> = output<IssueDraft>();
  readonly dismissed: OutputEmitterRef<void> = output<void>();

  private readonly _id = nextId++;
  protected readonly titleId = `fd-issue-preview-title-${this._id}`;
  protected readonly titleInputId = `fd-issue-preview-title-input-${this._id}`;
  protected readonly titleErrorId = `fd-issue-preview-title-error-${this._id}`;
  protected readonly bodyInputId = `fd-issue-preview-body-${this._id}`;
  protected readonly bodyHintId = `fd-issue-preview-body-hint-${this._id}`;
  protected readonly titleMax = ISSUE_TITLE_MAX;
  protected readonly bodyMax = ISSUE_BODY_MAX;

  protected readonly title: WritableSignal<string> = signal('');
  protected readonly body: WritableSignal<string> = signal('');

  protected readonly titleError: Signal<string | null> = computed(() => {
    const title = this.title().trim();
    if (title.length === 0) {
      return 'Enter a title.';
    }
    return title.length > ISSUE_TITLE_MAX
      ? `Keep the title within ${ISSUE_TITLE_MAX} characters.`
      : null;
  });

  protected readonly valid: Signal<boolean> = computed(
    () => this.titleError() === null && this.body().length <= ISSUE_BODY_MAX,
  );

  private readonly _dialog: Signal<ElementRef<HTMLDialogElement>> =
    viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  constructor() {
    effect(() => {
      const open = this.open();
      if (open) {
        const draft = untracked(() => this.draft());
        this.title.set(draft?.title ?? '');
        this.body.set(draft?.body ?? '');
      }
      syncModalDialog(this._dialog().nativeElement, open);
    });
  }

  protected submit(event: Event): void {
    event.preventDefault();
    if (this.submitting() || !this.valid()) {
      return;
    }
    this.confirmed.emit({ title: this.title().trim(), body: this.body() });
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
