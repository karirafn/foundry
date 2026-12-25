import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { SignInPageComponent } from './sign-in-page';
import { FakeBrowserLocation, provideFakeBrowserLocation } from '../../core/testing/fake-browser-location';

async function render(url = '/sign-in') {
  const location = new FakeBrowserLocation('/sign-in');
  TestBed.configureTestingModule({
    providers: [
      provideRouter([{ path: 'sign-in', component: SignInPageComponent }]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideFakeBrowserLocation(location),
    ],
  });
  const harness = await RouterTestingHarness.create(url);
  const host = harness.routeNativeElement as HTMLElement;
  return { harness, host, location, httpMock: TestBed.inject(HttpTestingController) };
}

function field(host: HTMLElement): HTMLInputElement {
  return host.querySelector('#sign-in-access-key') as HTMLInputElement;
}

function alertText(host: HTMLElement): string {
  return (host.querySelector('[role="alert"]') as HTMLElement).textContent?.trim() ?? '';
}

async function submitKey(harness: RouterTestingHarness, host: HTMLElement, key: string): Promise<void> {
  const input = field(host);
  input.value = key;
  input.dispatchEvent(new Event('input'));
  (host.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit', { cancelable: true }));
  await harness.fixture.whenStable();
}

describe('SignInPageComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('labels a password field for the browser to fill and focuses it on load', async () => {
    // Act
    const { harness, host } = await render();
    await harness.fixture.whenStable();

    // Assert
    const input = field(host);
    expect(input.type).toBe('password');
    expect(input.autocomplete).toBe('current-password');
    expect(host.querySelector('label[for="sign-in-access-key"]')?.textContent?.trim()).toBe('Access key');
    expect(document.activeElement).toBe(input);
  });

  it('names the file that holds the key', async () => {
    // Act
    const { host } = await render();

    // Assert
    expect(host.textContent).toContain('The key is in data/access-key in the WebApi folder on the Foundry host.');
  });

  it('posts the typed key and loads the return URL with a full page load', async () => {
    // Arrange
    const { harness, host, location, httpMock } = await render('/sign-in?returnUrl=%2Fissues%2F42%3Ftab%3Dlog');

    // Act
    await submitKey(harness, host, 'the-access-key');
    const request = httpMock.expectOne('/api/session');
    request.flush(null, { status: 204, statusText: 'No Content' });

    // Assert
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ accessKey: 'the-access-key' });
    expect(location.assigned).toEqual(['/issues/42?tab=log']);
  });

  it('loads the Board when the return URL leaves the dashboard', async () => {
    // Arrange
    const { harness, host, location, httpMock } = await render('/sign-in?returnUrl=%2F%2Fattacker.example');

    // Act
    await submitKey(harness, host, 'the-access-key');
    httpMock.expectOne('/api/session').flush(null, { status: 204, statusText: 'No Content' });

    // Assert
    expect(location.assigned).toEqual(['/']);
  });

  it('says a wrong key is not correct, keeps it typed and returns focus to the field', async () => {
    // Arrange
    const { harness, host, location, httpMock } = await render();
    await submitKey(harness, host, 'not-the-key');
    (host.querySelector('button') as HTMLButtonElement).focus();

    // Act
    httpMock.expectOne('/api/session').flush({ title: 'Access key not accepted' }, { status: 401, statusText: 'Unauthorized' });
    await harness.fixture.whenStable();

    // Assert
    expect(alertText(host)).toBe('That key is not correct.');
    expect(field(host).value).toBe('not-the-key');
    expect(field(host).getAttribute('aria-describedby')).toBe('sign-in-error');
    expect(document.activeElement).toBe(field(host));
    expect(location.assigned).toEqual([]);
  });

  it('says Foundry is not reachable when the request fails', async () => {
    // Arrange
    const { harness, host, httpMock } = await render();
    await submitKey(harness, host, 'the-access-key');

    // Act
    httpMock.expectOne('/api/session').error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await harness.fixture.whenStable();

    // Assert
    expect(alertText(host)).toBe('Foundry is not reachable. Try again.');
  });

  it('sends one request while a sign-in is in flight', async () => {
    // Arrange
    const { harness, host, httpMock } = await render();
    await submitKey(harness, host, 'the-access-key');

    // Act
    (host.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit', { cancelable: true }));
    await harness.fixture.whenStable();

    // Assert
    expect(httpMock.match('/api/session')).toHaveLength(1);
  });
});
