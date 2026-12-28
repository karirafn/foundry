import { Component, input } from '@angular/core';

@Component({
  selector: 'fd-empty-state',
  standalone: true,
  template: `
    <div class="empty-state">
      <h2 class="empty-state__title">{{ title() }}</h2>
      @if (detail(); as detail) {
        <p class="empty-state__detail">{{ detail }}</p>
      }
      <ng-content />
    </div>
  `,
  styleUrl: './empty-state.scss',
})
export class EmptyStateComponent {
  readonly title = input.required<string>();
  readonly detail = input<string>();
}
