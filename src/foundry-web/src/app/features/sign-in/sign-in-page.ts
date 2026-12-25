import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Signal,
  WritableSignal,
  afterNextRender,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute } from '@angular/router';
import { BROWSER_LOCATION } from '../../core/services/sign-in-redirect.service';
import { safeReturnUrl } from './return-url';

export const WRONG_KEY_MESSAGE = 'That key is not correct.';
export const UNREACHABLE_MESSAGE = 'Foundry is not reachable. Try again.';

/**
 * Exchanges the Access Key for an Operator Session. It sits outside the dashboard's shell, so it opens no hub
 * connection, and it leaves with a full page load so everything the shell starts runs with the session.
 */
@Component({
  selector: 'fd-sign-in-page',
  templateUrl: './sign-in-page.html',
  styleUrl: './sign-in-page.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SignInPageComponent {
  private readonly _http = inject(HttpClient);
  private readonly _location = inject(BROWSER_LOCATION);
  private readonly _route = inject(ActivatedRoute);
  private readonly _field: Signal<ElementRef<HTMLInputElement>> = viewChild.required('field');

  protected readonly accessKey: WritableSignal<string> = signal('');
  protected readonly submitting: WritableSignal<boolean> = signal(false);
  protected readonly error: WritableSignal<string | null> = signal(null);

  constructor() {
    afterNextRender(() => this._field().nativeElement.focus());
  }

  protected onInput(event: Event): void {
    this.accessKey.set((event.target as HTMLInputElement).value);
  }

  protected submit(event: Event): void {
    event.preventDefault();
    if (this.submitting()) {
      return;
    }
    this.submitting.set(true);
    this.error.set(null);
    this._http.post<void>('/api/session', { accessKey: this.accessKey() }).subscribe({
      next: () => this._location.assign(safeReturnUrl(this._route.snapshot.queryParamMap.get('returnUrl'))),
      error: (error: unknown) => {
        this.submitting.set(false);
        this.error.set(error instanceof HttpErrorResponse && error.status === 401 ? WRONG_KEY_MESSAGE : UNREACHABLE_MESSAGE);
        this._field().nativeElement.focus();
      },
    });
  }
}
