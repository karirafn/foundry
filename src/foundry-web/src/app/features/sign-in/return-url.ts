import { SIGN_IN_PATH } from '../../core/services/sign-in-redirect.service';

/**
 * The page to load after signing in. Only a path within the dashboard is followed: `https://…`, `//host` and `/\host`
 * would leave it, so they, a missing value and the sign-in page itself become `/`.
 */
export function safeReturnUrl(returnUrl: string | null): string {
  if (returnUrl === null || !returnUrl.startsWith('/') || returnUrl[1] === '/' || returnUrl[1] === '\\') {
    return '/';
  }
  const path = returnUrl.split(/[?#]/)[0];
  return path === SIGN_IN_PATH ? '/' : returnUrl;
}
