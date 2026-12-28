import { ApplicationConfig, inject, provideAppInitializer, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ViewportScroller } from '@angular/common';
import { provideRouter, TitleStrategy, withInMemoryScrolling } from '@angular/router';

import { routes } from './app.routes';
import { SettingsService } from './core/services/settings.service';
import { AccountService } from './features/settings/accounts/account.service';
import { SettingsTitleStrategy } from './core/services/settings-title-strategy';
import { ContentViewportScroller } from './core/services/content-viewport-scroller';
import { sessionInterceptor } from './core/http/session.interceptor';
import { BROWSER_LOCATION, SIGN_IN_PATH } from './core/services/sign-in-redirect.service';
import { MOCK_PROVIDERS } from './core/mock/mock-providers';

/**
 * Loads what every dashboard page reads before the first render. Must run in an injection context. Without a session
 * the sign-in page's loads would only fail; the page it loads after signing in runs them again.
 */
export async function loadOperatorData(): Promise<void> {
  if (inject(BROWSER_LOCATION).pathname === SIGN_IN_PATH) {
    return;
  }
  const settingsService = inject(SettingsService);
  const accountService = inject(AccountService);
  await Promise.all([
    settingsService.loadSettings(),
    accountService.loadAccounts(),
  ]);
}

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withInMemoryScrolling({ scrollPositionRestoration: 'enabled' })),
    provideHttpClient(withInterceptors([sessionInterceptor])),
    { provide: ViewportScroller, useClass: ContentViewportScroller },
    { provide: TitleStrategy, useClass: SettingsTitleStrategy },
    provideAppInitializer(loadOperatorData),
    // Last, so the mock build configuration's providers replace the HTTP backend and the hub transport.
    ...MOCK_PROVIDERS,
  ]
};
