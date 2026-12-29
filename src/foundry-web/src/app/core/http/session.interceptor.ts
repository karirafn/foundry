import { HttpErrorResponse, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { tap } from 'rxjs';
import { SignInRedirect } from '../services/sign-in-redirect.service';

/** Signing in answers 401 for a wrong key, which the sign-in page shows itself. */
function needsSession(request: HttpRequest<unknown>): boolean {
  const path = request.url.split(/[?#]/)[0];
  const isApi = path === '/api' || path.startsWith('/api/');
  const isSignIn = request.method === 'POST' && path === '/api/session';
  return isApi && !isSignIn;
}

/**
 * Every `/api` endpoint but signing in requires the Operator Session, so a 401 from one means the session is missing
 * or expired: the browser goes to sign in. The error still reaches the caller.
 */
export const sessionInterceptor: HttpInterceptorFn = (request, next) => {
  const signInRedirect = inject(SignInRedirect);
  return next(request).pipe(
    tap({
      error: (error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 401 && needsSession(request)) {
          signInRedirect.go();
        }
      },
    })
  );
};
