import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  InputSignal,
  Signal,
  WritableSignal,
  computed,
  effect,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { Subscription } from 'rxjs';
import { LogViewComponent } from '../../../shared/components/log-view/log-view';
import { WorkerRunService } from '../../workers/worker-run.service';
import { syncModalDialog } from '../modal-dialog';
import { TranscriptRole } from '../suggestion.model';

let nextId = 0;

/** Loading, loaded lines, or none because retention pruned the transcript. */
type Transcript = { readonly kind: 'loading' } | { readonly kind: 'removed' } | { readonly kind: 'loaded'; readonly lines: string[] };

const TITLES: Readonly<Record<TranscriptRole, string>> = {
  postmortem: 'Post-mortem transcript',
  retrospective: 'Audit transcript',
  vetting: 'Vetting transcript',
};

/**
 * A link-styled button that opens a run's stored transcript in a modal. There is no run page, so the transcript
 * is read here; a pruned one reads "Transcript removed". Closing the modal returns focus to the button.
 */
@Component({
  selector: 'fd-transcript-link',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [LogViewComponent],
  templateUrl: './transcript-link.html',
  styleUrl: './transcript-link.scss',
})
export class TranscriptLinkComponent {
  readonly workerRunId: InputSignal<string> = input.required<string>();
  readonly runRole: InputSignal<TranscriptRole> = input.required<TranscriptRole>();

  private readonly _runs = inject(WorkerRunService);
  protected readonly titleId = `fd-transcript-title-${nextId++}`;
  protected readonly title: Signal<string> = computed(() => TITLES[this.runRole()]);

  protected readonly open: WritableSignal<boolean> = signal(false);
  protected readonly transcript: WritableSignal<Transcript> = signal({ kind: 'loading' });

  private readonly _dialog: Signal<ElementRef<HTMLDialogElement>> =
    viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private readonly _button: Signal<ElementRef<HTMLButtonElement>> =
    viewChild.required<ElementRef<HTMLButtonElement>>('button');
  private _load: Subscription | null = null;

  constructor() {
    effect(() => syncModalDialog(this._dialog().nativeElement, this.open()));
    inject(DestroyRef).onDestroy(() => this._load?.unsubscribe());
  }

  protected show(): void {
    this.open.set(true);
    this.transcript.set({ kind: 'loading' });
    this._load?.unsubscribe();
    this._load = this._runs.getLog(this.workerRunId()).subscribe((text) =>
      this.transcript.set(text === null ? { kind: 'removed' } : { kind: 'loaded', lines: text.split('\n') }));
  }

  protected close(): void {
    this.open.set(false);
    this._load?.unsubscribe();
    // showModal() returns focus to the opener in browsers; this covers environments without it.
    this._button().nativeElement.focus();
  }

  /** Escape closes through the same path, so the state and the focus follow. */
  protected onCancel(event: Event): void {
    event.preventDefault();
    this.close();
  }
}
