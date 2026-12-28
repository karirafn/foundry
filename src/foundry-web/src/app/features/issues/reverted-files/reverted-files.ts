import { ChangeDetectionStrategy, Component, InputSignal, Signal, computed, input } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { RevertedFile, RevertedFileReason } from '../../workers/worker-run.model';
import { SafeHrefPipe } from '../../../shared/pipes/safe-href.pipe';
import { providerDisplayName } from '../../../shared/utils/provider.util';
import { formatFileSize } from '../../../shared/utils/format-file-size';

/** Rows shown before the rest move behind a "more files" disclosure. */
const VISIBLE_FILE_LIMIT = 10;

export interface ReasonDisplay {
  readonly label: string;
  /** Lowercase phrase for the row's screen-reader tail. */
  readonly spoken: string;
  readonly cssClass: string;
}

export const REASON_DISPLAY: Readonly<Record<RevertedFileReason, ReasonDisplay>> = {
  oversized: { label: 'Too large', spoken: 'too large', cssClass: 'badge--reverted-oversized' },
  binary: { label: 'Binary', spoken: 'binary', cssClass: 'badge--reverted-binary' },
};

/** A reason token as a chip: an unknown future token falls back to its raw text. */
export function reasonDisplay(reason: string): ReasonDisplay {
  return Object.hasOwn(REASON_DISPLAY, reason)
    ? REASON_DISPLAY[reason as RevertedFileReason]
    : { label: reason, spoken: reason, cssClass: 'badge--reverted-binary' };
}

interface RevertedFileRow {
  readonly path: string;
  readonly sha256: string | null;
  readonly fileUrl: string | null;
  readonly reason: ReasonDisplay;
  readonly size: string;
}

let nextId = 0;

/** Files the diff gate reverted in a separate commit before pushing, shown in the run block. */
@Component({
  selector: 'fd-reverted-files',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ng-template #fileRow let-row>
      <li class="reverted-files__row">
        <code class="reverted-files__path">{{ row.path }}</code>
        <span class="badge reverted-files__chip" [class]="row.reason.cssClass" aria-hidden="true">{{ row.reason.label }}</span>
        <span class="reverted-files__size" aria-hidden="true">{{ row.size }}</span>
        <span class="sr-only">, {{ row.reason.spoken }}, {{ row.size }}</span>
        @if (row.fileUrl | safeHref; as href) {
          <a class="reverted-files__link" [href]="href" target="_blank" rel="noopener noreferrer"
            [attr.aria-label]="'Open ' + row.path + ' on ' + providerName()">Open on {{ providerName() }}</a>
        }
        @if (row.sha256) {
          <span class="reverted-files__sha">sha256 {{ row.sha256 }}</span>
        }
      </li>
    </ng-template>

    <div class="reverted-files">
      <span class="reverted-files__key" [id]="headingId">Reverted by the diff gate</span>
      <p class="reverted-files__note">
        The diff gate reverted these files in a separate commit before pushing.
        The pull request body lists them too.
      </p>
      <ul class="reverted-files__list" role="list" [attr.aria-labelledby]="headingId">
        @for (row of visibleRows(); track $index) {
          <ng-container *ngTemplateOutlet="fileRow; context: { $implicit: row }" />
        }
      </ul>
      @if (overflowRows().length > 0) {
        <details class="reverted-files__overflow">
          <summary>{{ overflowSummary() }}</summary>
          <ul class="reverted-files__list" role="list" [attr.aria-labelledby]="headingId">
            @for (row of overflowRows(); track $index) {
              <ng-container *ngTemplateOutlet="fileRow; context: { $implicit: row }" />
            }
          </ul>
        </details>
      }
    </div>
  `,
  styleUrl: './reverted-files.scss',
  imports: [NgTemplateOutlet, SafeHrefPipe],
})
export class RevertedFilesComponent {
  readonly files: InputSignal<readonly RevertedFile[]> = input.required<readonly RevertedFile[]>();

  /** The provider of the issue, for the file link's label. */
  readonly providerType: InputSignal<string> = input<string>('');

  protected readonly providerName: Signal<string> = computed(() => providerDisplayName(this.providerType()) || 'the provider');

  protected readonly headingId: string = `reverted-files-heading-${nextId++}`;

  private readonly _rows: Signal<readonly RevertedFileRow[]> = computed(() =>
    this.files().map((file) => ({
      path: file.path,
      sha256: file.sha256 ?? null,
      fileUrl: file.fileUrl ?? null,
      // An unknown future reason falls back to the binary styling rather than breaking the row.
      reason: reasonDisplay(file.reason),
      size: formatFileSize(file.sizeBytes),
    })));

  protected readonly visibleRows: Signal<readonly RevertedFileRow[]> = computed(() =>
    this._rows().slice(0, VISIBLE_FILE_LIMIT));

  protected readonly overflowRows: Signal<readonly RevertedFileRow[]> = computed(() =>
    this._rows().slice(VISIBLE_FILE_LIMIT));

  protected readonly overflowSummary: Signal<string> = computed(() => {
    const count = this.overflowRows().length;
    return count === 1 ? '1 more file' : `${count} more files`;
  });
}
