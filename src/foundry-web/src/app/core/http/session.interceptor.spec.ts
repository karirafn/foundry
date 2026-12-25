import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { sessionInterceptor } from './session.interceptor';
import { FakeBrowserLocation, provideFakeBrowserLocation } from '../testing/fake-browser-location';

const UNAUTHORIZED = { status: 401, statusText: 'Unauthorized' };

function setup(location = new FakeBrowserLocation('/board', '?q=1')) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(withInterceptors([sessionInterceptor])),
      provideHttpClientTesting(),
      provideFakeBrowserLocation(location),
    ],
  });
  return { http: TestBed.inject(HttpClient), httpMock: TestBed.inject(HttpTestingController), location };
}

describe('sessionInterceptor', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('sends the browser to sign in when an API call is refused, and the caller still sees the error', () => {
    // Arrange
    const { http, httpMock, location } = setup();
    let status: number | undefined;

    // Act
    http.get('/api/accounts').subscribe({ error: (error: { status: number }) => (status = error.status) });
    httpMock.expectOne('/api/accounts').flush(null, UNAUTHORIZED);

    // Assert
    expect(location.assigned).toEqual(['/sign-in?returnUrl=%2Fboard%3Fq%3D1']);
    expect(status).toBe(401);
  });

  it('goes to sign in once when several calls are refused together', () => {
    // Arrange
    const { http, httpMock, location } = setup();

    // Act
    http.get('/api/settings').subscribe({ error: () => undefined });
    http.get('/api/accounts').subscribe({ error: () => undefined });
    http.get('/api/issues').subscribe({ error: () => undefined });
    httpMock.expectOne('/api/settings').flush(null, UNAUTHORIZED);
    httpMock.expectOne('/api/accounts').flush(null, UNAUTHORIZED);
    httpMock.expectOne('/api/issues').flush(null, UNAUTHORIZED);

    // Assert
    expect(location.assigned).toHaveLength(1);
  });

  it('leaves a refused sign-in to the sign-in page', () => {
    // Arrange
    const { http, httpMock, location } = setup();

    // Act
    http.post('/api/session', { accessKey: 'wrong' }).subscribe({ error: () => undefined });
    httpMock.expectOne('/api/session').flush(null, UNAUTHORIZED);

    // Assert
    expect(location.assigned).toEqual([]);
  });

  it('ignores a 401 from outside the API', () => {
    // Arrange
    const { http, httpMock, location } = setup();

    // Act
    http.get('/assets/config.json').subscribe({ error: () => undefined });
    httpMock.expectOne('/assets/config.json').flush(null, UNAUTHORIZED);

    // Assert
    expect(location.assigned).toEqual([]);
  });

  it('ignores an API error other than 401', () => {
    // Arrange
    const { http, httpMock, location } = setup();

    // Act
    http.get('/api/accounts').subscribe({ error: () => undefined });
    httpMock.expectOne('/api/accounts').flush(null, { status: 403, statusText: 'Forbidden' });

    // Assert
    expect(location.assigned).toEqual([]);
  });
});
