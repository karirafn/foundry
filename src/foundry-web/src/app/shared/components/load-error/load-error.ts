import { Component, ElementRef, input, output, viewChild } from '@angular/core';

@Component({
  selector: 'fd-load-error',
  standalone: true,
  template: `
    <div class="load-error" role="alert">
      <svg
        class="load-error__icon"
        xmlns="http://www.w3.org/2000/svg"
        width="16"
        height="16"
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        stroke-width="2"
        stroke-linecap="round"
        stroke-linejoin="round"
        aria-hidden="true"
      >
        <circle cx="12" cy="12" r="10" />
        <line x1="12" y1="8" x2="12" y2="12" />
        <line x1="12" y1="16" x2="12.01" y2="16" />
      </svg>
      <span #messageEl class="load-error__message" tabindex="-1">{{ message() }}</span>
      <button type="button" class="load-error__retry" (click)="retry.emit()">Retry</button>
      <ng-content />
    </div>
  `,
  styleUrl: './load-error.scss',
})
export class LoadErrorComponent {
  readonly message = input.required<string>();
  readonly retry = output<void>();
  private readonly _messageEl = viewChild.required<ElementRef<HTMLElement>>('messageEl');

  focus(): void {
    this._messageEl().nativeElement.focus();
  }
}
