import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  InputSignal,
  Signal,
  WritableSignal,
  computed,
  inject,
  input,
  signal,
} from '@angular/core';
import { IssueSummary } from '../../issues/issue.model';
import { IssueTimeline } from '../timeline/timeline.model';
import { SpendView, spendView } from './side-column.model';

let nextId = 0;

// Wall time is shown to the minute; an open round's grows while the page is open.
const CLOCK_TICK_MS = 15_000;

/** Runs, cost, tokens and wall time, with a bar of where the time went when the Timeline can say. */
@Component({
  selector: 'fd-spend-group',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrl: './side-group.scss',
  template: `
    @if (view(); as v) {
      <section [attr.aria-labelledby]="headingId">
        <h2 class="side-group__heading" [id]="headingId">Spend</h2>
        @if (v.figures.length > 0) {
          <dl class="side-group__figures">
            @for (f of v.figures; track f.caption) {
              <div><dd>
                  <span [attr.aria-hidden]="f.srText === null ? null : 'true'" [attr.title]="f.title">{{ f.value }}</span>
                  @if (f.srText; as sr) {
                    <span class="sr-only">{{ sr }}</span>
                  }
                </dd><dt>{{ f.caption }}</dt></div>
            }
          </dl>
        }
        @if (v.segments; as segments) {
          <div class="side-group__bar" role="img" [attr.aria-label]="v.barLabel">
            @for (s of segments; track s.tone) {
              <i [class]="'side-group__tone--' + s.tone" [style.--grow]="s.ms"></i>
            }
          </div>
          <ul class="side-group__time">
            @for (s of segments; track s.tone) {
              <li [class]="'side-group__tone--' + s.tone">
                <span><span class="side-group__swatch" aria-hidden="true"></span>{{ s.label }}</span>
                <b>{{ s.duration }}</b>
              </li>
            }
          </ul>
        }
        @if (v.downtimeNote; as note) {
          <p class="side-group__downtime">{{ note }}</p>
        }
      </section>
    }
  `,
})
export class SpendGroupComponent {
  readonly summary: InputSignal<IssueSummary | null> = input<IssueSummary | null>(null);
  /** The page's Timeline; null while it loads. */
  readonly timeline: InputSignal<IssueTimeline | null> = input<IssueTimeline | null>(null);

  protected readonly headingId = `side-spend-${nextId++}`;
  private readonly _now: WritableSignal<number> = signal(Date.now());
  protected readonly view: Signal<SpendView | null> = computed(() => spendView(this.summary(), this.timeline(), this._now()));

  constructor() {
    const timer = setInterval(() => this._now.set(Date.now()), CLOCK_TICK_MS);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }
}
