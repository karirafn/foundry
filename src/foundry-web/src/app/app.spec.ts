import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';
import { HUB_TRANSPORT_FACTORY, HubName, HubTransport } from './core/services/hub-connection';
import { FakeHubTransport } from './core/testing/fake-hub-transport';
import { FakeBrowserLocation, provideFakeBrowserLocation } from './core/testing/fake-browser-location';

describe('App on the sign-in page', () => {
  afterEach(() => TestBed.resetTestingModule());

  async function renderSignIn() {
    const hubsCreated: HubName[] = [];
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter(routes),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideFakeBrowserLocation(new FakeBrowserLocation('/sign-in')),
        {
          provide: HUB_TRANSPORT_FACTORY,
          useValue: (hub: HubName): HubTransport => {
            hubsCreated.push(hub);
            return new FakeHubTransport();
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(App);
    await TestBed.inject(Router).navigateByUrl('/sign-in?returnUrl=%2F');
    await fixture.whenStable();
    return { host: fixture.nativeElement as HTMLElement, hubsCreated };
  }

  it('renders the sign-in form without the dashboard around it', async () => {
    // Act
    const { host } = await renderSignIn();

    // Assert
    expect(host.querySelector('fd-sign-in-page form')).not.toBeNull();
    expect(host.querySelector('fd-shell')).toBeNull();
    expect(host.querySelector('header')).toBeNull();
    expect(host.querySelector('fd-system-banner')).toBeNull();
    expect(host.querySelector('fd-forge-overlay')).toBeNull();
    expect(host.querySelector('fd-connection-gate')).toBeNull();
  });

  it('opens no hub connection', async () => {
    // Act
    const { hubsCreated } = await renderSignIn();

    // Assert
    expect(hubsCreated).toEqual([]);
  });
});
