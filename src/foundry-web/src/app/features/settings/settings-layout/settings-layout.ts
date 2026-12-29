import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  OnInit,
  ViewChild,
  afterNextRender,
  inject,
  runInInjectionContext,
} from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { filter, skip } from 'rxjs/operators';
import { LoadErrorComponent } from '../../../shared/components/load-error/load-error';
import { SkeletonComponent } from '../../../shared/components/skeleton/skeleton';
import { SettingsService } from '../../../core/services/settings.service';

// h1 and h2 are the page's primary heading; h3+ are sub-section headings within the loaded page.
const HEADING_SELECTOR = 'h1, h2';

@Component({
  selector: 'fd-settings-layout',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, RouterLinkActive, RouterOutlet, LoadErrorComponent, SkeletonComponent],
  template: `
    <div class="settings-layout">
      <header class="settings-layout__header">
        <div>
          <h1 class="settings-layout__heading">Settings</h1>
          <p class="settings-layout__subtitle">How Foundry runs workers and connects to your providers.</p>
        </div>
      </header>

      @if (settingsService.loadError(); as loadError) {
        <fd-load-error [message]="loadError" (retry)="settingsService.loadSettings()" />
      }

      @if (settingsService.loading()) {
        <fd-skeleton label="Loading settings…" [count]="5" />
      }

      @if (!settingsService.loading() && !settingsService.loadError()) {
        <div class="settings-layout__body">
          <nav #sidebar class="settings-layout__sidebar" aria-label="Settings navigation">
            <a
              class="settings-layout__nav-link"
              routerLink="dispatch"
              routerLinkActive="settings-layout__nav-link--active"
              #dispatchLink="routerLinkActive"
              [attr.aria-current]="dispatchLink.isActive ? 'page' : null"
            >Dispatch</a>
            <a
              class="settings-layout__nav-link"
              routerLink="notifications"
              routerLinkActive="settings-layout__nav-link--active"
              #notificationsLink="routerLinkActive"
              [attr.aria-current]="notificationsLink.isActive ? 'page' : null"
            >Notifications</a>
            <a
              class="settings-layout__nav-link"
              routerLink="worker-image"
              routerLinkActive="settings-layout__nav-link--active"
              #workerImageLink="routerLinkActive"
              [attr.aria-current]="workerImageLink.isActive ? 'page' : null"
            >Worker image</a>
            <a
              class="settings-layout__nav-link"
              routerLink="worker-environment"
              routerLinkActive="settings-layout__nav-link--active"
              #workerEnvironmentLink="routerLinkActive"
              [attr.aria-current]="workerEnvironmentLink.isActive ? 'page' : null"
            >Worker environment</a>
            <a
              class="settings-layout__nav-link"
              routerLink="claude-code"
              routerLinkActive="settings-layout__nav-link--active"
              #claudeCodeLink="routerLinkActive"
              [attr.aria-current]="claudeCodeLink.isActive ? 'page' : null"
            >Claude Code</a>
            <a
              class="settings-layout__nav-link"
              routerLink="roles"
              routerLinkActive="settings-layout__nav-link--active"
              #rolesLink="routerLinkActive"
              [attr.aria-current]="rolesLink.isActive ? 'page' : null"
            >Worker roles</a>
            <a
              class="settings-layout__nav-link"
              routerLink="self-improvement"
              routerLinkActive="settings-layout__nav-link--active"
              #selfImprovementLink="routerLinkActive"
              [attr.aria-current]="selfImprovementLink.isActive ? 'page' : null"
            >Self-improvement</a>
            <a
              class="settings-layout__nav-link"
              routerLink="provider-hosts"
              routerLinkActive="settings-layout__nav-link--active"
              #providerHostsLink="routerLinkActive"
              [attr.aria-current]="providerHostsLink.isActive ? 'page' : null"
            >Provider hosts</a>

            <hr class="settings-layout__nav-divider" aria-hidden="true" />

            <a
              class="settings-layout__nav-link"
              routerLink="accounts"
              routerLinkActive="settings-layout__nav-link--active"
              #accountsLink="routerLinkActive"
              [attr.aria-current]="accountsLink.isActive ? 'page' : null"
            >Accounts</a>
            <a
              class="settings-layout__nav-link"
              routerLink="package-sources"
              routerLinkActive="settings-layout__nav-link--active"
              #packageSourcesLink="routerLinkActive"
              [attr.aria-current]="packageSourcesLink.isActive ? 'page' : null"
            >Package sources</a>
            <a
              class="settings-layout__nav-link"
              routerLink="repositories"
              routerLinkActive="settings-layout__nav-link--active"
              #repositoriesLink="routerLinkActive"
              [attr.aria-current]="repositoriesLink.isActive ? 'page' : null"
            >Repositories</a>
          </nav>
          <section #contentSection class="settings-layout__content" aria-label="Page content">
            <router-outlet />
          </section>
        </div>
      }
    </div>
  `,
  styleUrl: './settings-layout.scss',
})
export class SettingsLayoutComponent implements OnInit {
  protected readonly settingsService = inject(SettingsService);
  private readonly _router = inject(Router);
  private readonly _injector = inject(Injector);

  private _sidebar?: ElementRef<HTMLElement>;

  // The nav exists only after settings load, so the first scroll waits for it to render.
  @ViewChild('sidebar') private set sidebar(value: ElementRef<HTMLElement> | undefined) {
    this._sidebar = value;
    if (value) {
      afterNextRender(() => this._scrollActiveLinkIntoView(), { injector: this._injector });
    }
  }
  @ViewChild('contentSection') private readonly _contentSection?: ElementRef<HTMLElement>;

  constructor() {
    this._router.events
      .pipe(
        filter((e): e is NavigationEnd => e instanceof NavigationEnd),
        skip(1),
        takeUntilDestroyed(),
      )
      .subscribe(() => {
        runInInjectionContext(this._injector, () => {
          afterNextRender(() => {
            this._moveFocusToContent();
            this._scrollActiveLinkIntoView();
          });
        });
      });
  }

  ngOnInit(): void {
    this.settingsService.loadSettings();
  }

  private _scrollActiveLinkIntoView(): void {
    const nav = this._sidebar?.nativeElement;
    if (!nav || typeof nav.scrollTo !== 'function' || nav.scrollWidth <= nav.clientWidth) {
      return;
    }
    // The router's own state is read because routerLinkActive updates after this callback runs.
    const link = Array.from(nav.querySelectorAll<HTMLAnchorElement>('a[href]')).find((a) =>
      this._router.isActive(a.getAttribute('href')!, {
        paths: 'subset',
        queryParams: 'ignored',
        fragment: 'ignored',
        matrixParams: 'ignored',
      }),
    );
    if (!link) {
      return;
    }
    const reduceMotion =
      typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches;
    nav.scrollTo({
      left: link.offsetLeft - (nav.clientWidth - link.offsetWidth) / 2,
      behavior: reduceMotion ? 'auto' : 'smooth',
    });
  }

  private _moveFocusToContent(): void {
    const contentEl = this._contentSection?.nativeElement;
    if (!contentEl) {
      // Safe no-op: #contentSection is only rendered when settings are loaded and error-free
      // (see the @if block in the template). While settings are loading or errored, the
      // loading role="status" or error role="alert" region owns focus feedback instead.
      return;
    }

    const heading = contentEl.querySelector<HTMLElement>(HEADING_SELECTOR);
    if (heading) {
      heading.setAttribute('tabindex', '-1');
      heading.focus();
    } else {
      contentEl.setAttribute('tabindex', '-1');
      contentEl.focus();
    }
  }
}
