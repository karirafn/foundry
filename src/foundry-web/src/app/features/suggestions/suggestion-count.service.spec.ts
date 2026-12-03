import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { SuggestionCountService } from './suggestion-count.service';
import { buildItem } from './testing/suggestion.fixture';
import {
  FakeSuggestionSignalR,
  provideFakeSuggestionSignalR,
} from './testing/fake-suggestion-signalr';

function setup() {
  const hub = new FakeSuggestionSignalR();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideFakeSuggestionSignalR(hub)],
  });
  const svc = TestBed.inject(SuggestionCountService);
  const http = TestBed.inject(HttpTestingController);
  return { svc, http, hub };
}

function expectCount(http: HttpTestingController): TestRequest {
  return http.expectOne((r) => r.url === '/api/suggestions');
}

function flushTotal(req: TestRequest, total: number): void {
  req.flush({ items: [], nextCursor: null, total });
}

describe('SuggestionCountService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks for one open suggestion on construction and takes the count from the total', () => {
    // Arrange
    const { svc, http } = setup();

    // Act
    const req = expectCount(http);
    flushTotal(req, 7);

    // Assert
    expect(req.request.params.getAll('state')).toEqual(['open']);
    expect(req.request.params.has('target')).toBe(false);
    expect(req.request.params.has('cursor')).toBe(false);
    expect(req.request.params.get('limit')).toBe('1');
    expect(svc.pendingCount()).toBe(7);
  });

  it('is null until the first count arrives', () => {
    // Arrange
    const { svc, http } = setup();

    // Assert
    expect(svc.pendingCount()).toBeNull();
    flushTotal(expectCount(http), 0);
  });

  it('refetches the count on each suggestion update', () => {
    // Arrange
    const { svc, http, hub } = setup();
    flushTotal(expectCount(http), 1);

    // Act
    hub.updated.next(buildItem());
    flushTotal(expectCount(http), 2);
    hub.updated.next(buildItem({ id: 's-2' }));
    flushTotal(expectCount(http), 3);

    // Assert
    expect(svc.pendingCount()).toBe(3);
  });

  it('refetches the count on each reconnect', () => {
    // Arrange
    const { svc, http, hub } = setup();
    flushTotal(expectCount(http), 1);

    // Act
    hub.reconnected.next();
    flushTotal(expectCount(http), 4);

    // Assert
    expect(svc.pendingCount()).toBe(4);
  });

  it('clears the count when a fetch fails', () => {
    // Arrange
    const { svc, http, hub } = setup();
    flushTotal(expectCount(http), 5);

    // Act
    hub.updated.next(buildItem());
    expectCount(http).flush(null, { status: 500, statusText: 'Server Error' });

    // Assert
    expect(svc.pendingCount()).toBeNull();
  });

  it('keeps counting after a failed fetch', () => {
    // Arrange
    const { svc, http, hub } = setup();
    expectCount(http).flush(null, { status: 500, statusText: 'Server Error' });

    // Act
    hub.reconnected.next();
    flushTotal(expectCount(http), 2);

    // Assert
    expect(svc.pendingCount()).toBe(2);
  });

  it('keeps the last count while the hub is only reconnecting', () => {
    // Arrange
    const { svc, http, hub } = setup();
    flushTotal(expectCount(http), 6);

    // Act
    hub.connectionStatus.set('reconnecting');

    // Assert
    expect(svc.pendingCount()).toBe(6);
  });

  it('cancels an in-flight fetch when a newer one starts, so the latest wins', () => {
    // Arrange
    const { svc, http, hub } = setup();
    const first = expectCount(http);

    // Act
    hub.updated.next(buildItem());
    const second = expectCount(http);
    flushTotal(second, 9);

    // Assert
    expect(first.cancelled).toBe(true);
    expect(svc.pendingCount()).toBe(9);
  });
});
