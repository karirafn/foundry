import {
  ChangeDetectionStrategy,
  Component,
  InputSignal,
  OutputEmitterRef,
  input,
  output,
} from '@angular/core';
import { STATE_LABELS, SuggestionListItem, TYPE_LABELS } from '../suggestion.model';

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
  template: `
    <ol class="suggestion-list" aria-label="Suggestions, highest ranked first">
      @for (item of items(); track item.id) {
        <li class="suggestion-list__item" [attr.data-suggestion-id]="item.id">
          <button
            type="button"
            class="suggestion-row"
            data-sheet-swap
            [class.suggestion-row--selected]="item.id === selectedId()"
            [attr.aria-current]="item.id === selectedId() ? 'true' : null"
            (click)="open.emit({ id: item.id, invoker: $any($event.currentTarget) })"
          >
            <span class="suggestion-row__title">{{ item.title }}</span>
            <span class="suggestion-row__meta">
              <span class="suggestion-row__target">{{ item.targetName }}</span>
              <span class="suggestion-row__fact">{{ typeLabels[item.type] }}</span>
              <span class="suggestion-row__fact">Benefit {{ item.benefit }}/5</span>
              <span class="suggestion-row__fact">Effort {{ item.effort }}</span>
              @if (item.sightings === 1) {
                <span class="suggestion-row__tag suggestion-row__tag--once">Seen once</span>
              } @else {
                <span class="suggestion-row__fact">{{ item.sightings }} sightings</span>
              }
            </span>
            <span class="suggestion-row__tags">
              <span
                class="suggestion-row__tag suggestion-row__tag--state"
                [attr.data-state]="item.state"
                >{{ stateLabels[item.state] }}</span
              >
              @if (item.reRaised) {
                <span class="suggestion-row__tag suggestion-row__tag--reraised">Re-raised</span>
              }
            </span>
            @if (showStateReason() && item.stateReason) {
              <span class="suggestion-row__reason">{{ item.stateReason }}</span>
            }
          </button>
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
  readonly selectedId: InputSignal<string | null> = input<string | null>(null);
  readonly open: OutputEmitterRef<SuggestionOpenRequest> = output<SuggestionOpenRequest>();

  protected readonly stateLabels = STATE_LABELS;
  protected readonly typeLabels = TYPE_LABELS;
}
