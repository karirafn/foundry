import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { DeadLettersService } from './dead-letters.service';

function setup() {
  TestBed.configureTestingModule({
    providers: [DeadLettersService, provideHttpClient(), provideHttpClientTesting()],
  });

  return { svc: TestBed.inject(DeadLettersService), http: TestBed.inject(HttpTestingController) };
}

describe('DeadLettersService', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
  });

  it('should POST the replay and answer the number of events', () => {
    // Arrange
    const { svc, http } = setup();
    let replayed: number | undefined;

    // Act
    svc.replay().subscribe((n) => (replayed = n));
    const req = http.expectOne('/api/system/dead-letters/replay');
    req.flush(4);

    // Assert
    expect(req.request.method).toBe('POST');
    expect(replayed).toBe(4);
  });

  it('should DELETE the dead letters and answer the number of events', () => {
    // Arrange
    const { svc, http } = setup();
    let discarded: number | undefined;

    // Act
    svc.discard().subscribe((n) => (discarded = n));
    const req = http.expectOne('/api/system/dead-letters');
    req.flush(2);

    // Assert
    expect(req.request.method).toBe('DELETE');
    expect(discarded).toBe(2);
  });
});
