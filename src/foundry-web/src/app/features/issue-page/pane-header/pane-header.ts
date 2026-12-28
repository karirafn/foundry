import { ChangeDetectionStrategy, Component, InputSignal, Signal, computed, input } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { SafeHrefPipe } from '../../../shared/pipes/safe-href.pipe';
import { providerDisplayName, providerTerminology } from '../../../shared/utils/provider.util';
import { IssueSummary } from '../../issues/issue.model';

/**
 * The issue page's header: one `h1` with the issue number and title, then one line with the
 * repository, the author and links to the issue and its pull request. It renders from the summary,
 * so it shows before the detail loads; with no summary it shows skeleton bars.
 */
@Component({
  selector: 'fd-pane-header',
  imports: [NgTemplateOutlet, SafeHrefPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="pane-header">
      @if (issue(); as i) {
        <h1 [id]="titleId()" class="pane-header__title" tabindex="-1" [attr.title]="i.title">
          <span class="pane-header__number">#{{ i.issueNumber }}</span>&ngsp;<span
            class="pane-header__title-text"
            >{{ i.title }}</span
          >
        </h1>
        <div class="pane-header__meta">
          <span class="pane-header__repo">{{ i.repositorySlug }}</span>
          @if (author(); as author) {
            <span class="pane-header__author">Opened by {{ author }}</span>
          }
          <span class="pane-header__links">
            @if (i.url | safeHref; as issueHref) {
              <a
                class="pane-header__link"
                [href]="issueHref"
                target="_blank"
                rel="noopener noreferrer"
                [attr.aria-label]="'View issue #' + i.issueNumber + ' on ' + providerName()"
              >View issue<ng-container [ngTemplateOutlet]="externalIcon" /></a>
            }
            @if (pullRequestUrl() | safeHref; as prHref) {
              <a
                class="pane-header__link"
                [href]="prHref"
                target="_blank"
                rel="noopener noreferrer"
                [attr.aria-label]="'View ' + pullRequestTerm() + ' for issue #' + i.issueNumber"
              >View {{ prAbbrev() }}<ng-container [ngTemplateOutlet]="externalIcon" /></a>
            }
          </span>
        </div>
      } @else {
        <h1 [id]="titleId()" class="pane-header__title" tabindex="-1" aria-busy="true">
          <span class="sr-only">Loading issue…</span>
          <span class="pane-header__bar pane-header__bar--short" aria-hidden="true"></span>
          <span class="pane-header__bar" aria-hidden="true"></span>
        </h1>
      }
    </header>

    <ng-template #externalIcon>
      <svg
        class="pane-header__icon"
        xmlns="http://www.w3.org/2000/svg"
        width="12"
        height="12"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="2"
        stroke-linecap="round"
        stroke-linejoin="round"
        aria-hidden="true"
        focusable="false"
      >
        <path d="M14 3h7v7M10 14 21 3M21 14v7H3V3h7" />
      </svg>
    </ng-template>
  `,
  styleUrl: './pane-header.scss',
})
export class PaneHeaderComponent {
  readonly issue: InputSignal<IssueSummary | null> = input.required<IssueSummary | null>();
  readonly titleId: InputSignal<string> = input.required<string>();
  /** The pull request, when the issue has one; the summary or the run's publish carries it. */
  readonly pullRequestUrl: InputSignal<string | null> = input<string | null>(null);
  /** Who opened the issue, from its detail; null until the detail lands. */
  readonly author: InputSignal<string | null> = input<string | null>(null);

  protected readonly providerName: Signal<string> = computed(
    () => providerDisplayName(this.issue()?.providerType ?? '') || 'the provider');
  protected readonly pullRequestTerm: Signal<string> = computed(
    () => providerTerminology(this.issue()?.providerType ?? '').pullRequest.toLowerCase());
  protected readonly prAbbrev: Signal<string> = computed(
    () => providerTerminology(this.issue()?.providerType ?? '').prAbbrev);
}
