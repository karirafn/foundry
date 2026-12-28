import { formatDate } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  Signal,
  computed,
  InputSignal,
  LOCALE_ID,
  OutputEmitterRef,
  inject,
  input,
  output,
} from '@angular/core';
import {
  SuggestionEffort,
  SuggestionListItem,
  SuggestionOrigin,
  TYPE_LABELS,
  leadReason,
  reworkCount,
  shortTarget,
  stateLabel,
} from '../suggestion.model';
import { SuggestionVettingComponent, hasVettingDetails } from '../suggestion-vetting/suggestion-vetting';
import type { SuggestionView } from '../suggestions-page/suggestions-page';

export interface SuggestionOpenRequest {
  readonly id: string;
  /** The row's button, so focus can return to it when the sheet closes. */
  readonly invoker: HTMLElement;
}

/**
 * The ranked suggestion rows, in the order the server returned them: this component never sorts.
 * Each row is a button that opens the suggestion's sheet. Every text field is model-written and is
 * rendered by interpolation only.
 */
@Component({
  selector: 'fd-suggestion-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [SuggestionVettingComponent],
  template: `
    <ol class="suggestion-list" aria-label="Suggestions, highest ranked first">
      @for (item of items(); track item.id; let i = $index) {
        <li
          class="suggestion-list__item"
          [class.fd-board-collapse]="leavingIds().has(item.id)"
          [class.suggestion-list__item--arrived]="arrivedIds().has(item.id)"
          [class.fd-board-moved]="movedIds().has(item.id)"
          [class.suggestion-list__item--vetting]="hasVettingDetails(item)"
          [style.view-transition-name]="'fd-card-' + item.id"
          [style.view-transition-class]="'fd-card'"
          [attr.data-suggestion-id]="item.id"
        >
          <button
            type="button"
            class="suggestion-row"
            data-sheet-swap
            [class.suggestion-row--lead]="isLead(i)"
            [class.suggestion-row--selected]="item.id === selectedId()"
            [attr.aria-current]="item.id === selectedId() ? 'true' : null"
            (click)="open.emit({ id: item.id, invoker: $any($event.currentTarget) })"
          >
            <span class="suggestion-row__main">
              @if (isLead(i)) {
                <span class="suggestion-row__lead">
                  <span class="suggestion-row__lead-label">Up next</span>
                  @if (leadText(); as reason) {
                    <span class="suggestion-row__lead-reason">{{ reason }}</span>
                  }
                </span>
              }
              <span class="suggestion-row__head">
                <span class="suggestion-row__title">{{ item.title }}</span>
                <span class="suggestion-row__tags">
                  @if (view() !== 'pending') {
                    <span
                      class="suggestion-row__tag suggestion-row__tag--state"
                      [attr.data-state]="item.state"
                      >{{ stateLabel(item.state) }}</span
                    >
                  }
                  @if (reworkCount(item); as reworks) {
                    <span class="suggestion-row__tag suggestion-row__tag--reworked"
                      >Reworked {{ reworks }}×</span
                    >
                  }
                  @if (item.reRaised) {
                    <span class="suggestion-row__tag suggestion-row__tag--reraised">Re-raised</span>
                  }
                </span>
              </span>
              <span class="suggestion-row__summary">{{ item.summary }}</span>
              <span class="suggestion-row__meta">
                <span class="suggestion-row__type">
                @switch (item.type) {
                  @case ('bug') {
                    <svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                      <path d="M5.5 5.5a2.5 2.5 0 0 1 5 0M8 6.5v7M5 8.5a3 4 0 0 0 6 0V8a3 3 0 0 0-6 0zM5 9H2M11 9h3M5.5 12.5 3.5 14M10.5 12.5l2 1.5M5.5 4 4 2.5M10.5 4 12 2.5" />
                    </svg>
                  }
                  @case ('feature') {
                    <svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                      <path d="M8 1.5C8.4 5 9.5 6.6 14.5 8 9.5 9.4 8.4 11 8 14.5 7.6 11 6.5 9.4 1.5 8 6.5 6.6 7.6 5 8 1.5Z" />
                    </svg>
                  }
                  @case ('refactor') {
                    <svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                      <path d="M10.5 2.5a3 3 0 0 0-3.4 4L2 11.6a1.5 1.5 0 0 0 2.4 2.4L9.5 8.9a3 3 0 0 0 4-3.4l-2 2-1.5-.5-.5-1.5 2-2a3 3 0 0 0-1-.9Z" />
                    </svg>
                  }
                  @case ('documentation') {
                    <svg viewBox="0 0 16 16" width="14" height="14" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                      <path d="M3.5 1.5h6l3 3v10h-9zM9.5 1.5v3h3M5.5 8h5M5.5 10.5h5" />
                    </svg>
                  }
                }
                  {{ typeLabels[item.type] }}
                </span>
                <span aria-hidden="true">·</span>
                <span class="suggestion-row__target" [attr.title]="item.targetName">{{
                  shortTarget(item.targetName)
                }}</span>
                <span aria-hidden="true">·</span>
                <span class="suggestion-row__origin">{{ originText(item.origin) }}</span>
                <span aria-hidden="true">·</span>
                <span class="suggestion-row__seen">{{ seenText(item.sightings) }}</span>
              </span>
              @if (showStateReason() && item.stateReason) {
                <span class="suggestion-row__reason">{{ item.stateReason }}</span>
              }
            </span>
            <span class="suggestion-row__gauges">
              <span class="suggestion-row__gauge">
                <span class="suggestion-row__caption">Benefit</span>
                <span
                  class="suggestion-row__meter"
                  role="img"
                  [attr.aria-label]="'Benefit ' + item.benefit + ' of 5'"
                >
                  @for (n of segments; track n) {
                    <span
                      class="suggestion-row__segment"
                      [class.suggestion-row__segment--filled]="n <= item.benefit"
                    ></span>
                  }
                </span>
              </span>
              <span class="suggestion-row__gauge">
                <span class="suggestion-row__caption">Effort</span>
                <span
                  class="suggestion-row__chip"
                  [attr.data-effort]="item.effort"
                  [attr.aria-label]="effortLabels[item.effort]"
                  >{{ item.effort }}</span
                >
              </span>
            </span>
          </button>
          @if (hasVettingDetails(item)) {
            <fd-suggestion-vetting
              class="suggestion-list__vetting"
              [item]="item"
              (changed)="changed.emit($event)"
            />
          }
        </li>
      }
    </ol>
  `,
  styleUrl: './suggestion-list.scss',
})
export class SuggestionListComponent {
  readonly items: InputSignal<readonly SuggestionListItem[]> =
    input.required<readonly SuggestionListItem[]>();
  /** Shows each row's state reason, for the views where the reason is the point (withdrawn / stale). */
  readonly showStateReason: InputSignal<boolean> = input<boolean>(false);
  /** Under 'pending' the first row is the lead row, "Up next". */
  readonly view: InputSignal<SuggestionView> = input<SuggestionView>('all');
  /** Rows that arrived through a live update: they enter once. */
  readonly arrivedIds: InputSignal<ReadonlySet<string>> = input<ReadonlySet<string>>(new Set());
  /** Rows that changed place without a glide: they fade in once. */
  readonly movedIds: InputSignal<ReadonlySet<string>> = input<ReadonlySet<string>>(new Set());
  /** Rows that left the view and are folding away before the page drops them. */
  readonly leavingIds: InputSignal<ReadonlySet<string>> = input<ReadonlySet<string>>(new Set());
  readonly selectedId: InputSignal<string | null> = input<string | null>(null);
  readonly open: OutputEmitterRef<SuggestionOpenRequest> = output<SuggestionOpenRequest>();
  /** A suggestion changed through an action beneath its row (a vetting retry). */
  readonly changed: OutputEmitterRef<SuggestionListItem> = output<SuggestionListItem>();

  private readonly _locale: string = inject(LOCALE_ID);
  protected readonly shortTarget = shortTarget;
  protected readonly stateLabel = stateLabel;
  protected readonly reworkCount = reworkCount;
  protected readonly hasVettingDetails = hasVettingDetails;
  protected readonly typeLabels = TYPE_LABELS;
  protected readonly segments: readonly number[] = [1, 2, 3, 4, 5];
  protected readonly effortLabels: Readonly<Record<SuggestionEffort, string>> = {
    S: 'Effort small',
    M: 'Effort medium',
    L: 'Effort large',
  };

  protected readonly leadText: Signal<string | null> = computed(() => {
    const [first, second] = this.items();
    return first ? leadReason(first, second ?? null) : null;
  });

  protected originText(origin: SuggestionOrigin): string {
    const at = new Date(origin.at);
    const format = at.getFullYear() === new Date().getFullYear() ? 'MMM d' : 'MMM d, y';
    const when = formatDate(at, format, this._locale);
    if (origin.role === 'retrospective') {
      return `Audit · ${when}`;
    }
    const issue = origin.issueNumber === null ? '' : ` #${origin.issueNumber}`;
    return `Post-mortem${issue} · ${when}`;
  }

  protected seenText(sightings: number): string {
    return sightings === 1 ? 'Seen once' : `Seen ${sightings}×`;
  }

  protected isLead(index: number): boolean {
    return index === 0 && this.view() === 'pending';
  }
}
