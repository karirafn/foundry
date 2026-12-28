import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { IssueFiling } from './suggestion.model';
import { SuggestionService } from './suggestion.service';

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { svc: TestBed.inject(SuggestionService), http: TestBed.inject(HttpTestingController) };
}

describe('SuggestionService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('repeats the state parameter and sends the target, cursor and limit', () => {
    // Arrange
    const { svc, http } = setup();

    // Act
    svc
      .list({ states: ['withdrawn', 'stale'], target: 'foundry', cursor: 'abc', limit: 75 })
      .subscribe();
    const req = http.expectOne((r) => r.url === '/api/suggestions');

    // Assert
    expect(req.request.params.getAll('state')).toEqual(['withdrawn', 'stale']);
    expect(req.request.params.get('target')).toBe('foundry');
    expect(req.request.params.get('cursor')).toBe('abc');
    expect(req.request.params.get('limit')).toBe('75');
    req.flush({ items: [], nextCursor: null });
  });

  it('omits the state, target and cursor parameters for an unfiltered first page', () => {
    // Arrange
    const { svc, http } = setup();

    // Act
    svc.list({ states: [], target: null, cursor: null }).subscribe();
    const req = http.expectOne((r) => r.url === '/api/suggestions');

    // Assert
    expect(req.request.params.keys()).toEqual(['limit']);
    expect(req.request.params.get('limit')).toBe('50');
    req.flush({ items: [], nextCursor: null });
  });

  it('sends run and change when a run is set', () => {
    // Arrange
    const { svc, http } = setup();

    // Act
    svc.list({ states: [], target: null, cursor: null, run: 'run-1', change: 'raised' }).subscribe();
    const req = http.expectOne((r) => r.url === '/api/suggestions');

    // Assert
    expect(req.request.params.get('run')).toBe('run-1');
    expect(req.request.params.get('change')).toBe('raised');
    req.flush({ items: [], nextCursor: null });
  });

  it('does not send a change without a run', () => {
    // Arrange
    const { svc, http } = setup();

    // Act
    svc.list({ states: [], target: null, cursor: null, run: null, change: 'raised' }).subscribe();
    const req = http.expectOne((r) => r.url === '/api/suggestions');

    // Assert
    expect(req.request.params.has('run')).toBe(false);
    expect(req.request.params.has('change')).toBe(false);
    req.flush({ items: [], nextCursor: null });
  });

  it('posts the dismissal reason', () => {
    // Arrange
    const { svc, http } = setup();

    // Act
    svc.dismiss('s-1', 'Already done').subscribe();
    const req = http.expectOne('/api/suggestions/s-1/dismiss');

    // Assert
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ reason: 'Already done' });
    req.flush({});
  });

  it('posts a vetting retry and returns the suggestion it answers with', () => {
    // Arrange
    const { svc, http } = setup();
    let answered: unknown = null;

    // Act
    svc.retryVetting('s-1').subscribe((item) => (answered = item));
    const req = http.expectOne('/api/suggestions/s-1/vetting/retry');
    req.flush({ id: 's-1', state: 'vetting' });

    // Assert
    expect(req.request.method).toBe('POST');
    expect(answered).toEqual({ id: 's-1', state: 'vetting' });
  });

  it('posts the edited issue draft', () => {
    // Arrange
    const { svc, http } = setup();

    // Act
    svc.createIssue('s-1', { title: 'T', body: 'B' }).subscribe();
    const req = http.expectOne('/api/suggestions/s-1/issue');

    // Assert
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ title: 'T', body: 'B' });
    req.flush(null, { status: 202, statusText: 'Accepted' });
  });

  it('reads a filing status that was never requested (404) as null', () => {
    // Arrange
    const { svc, http } = setup();
    let result: IssueFiling | null | undefined;

    // Act
    svc.filingStatus('s-1').subscribe((filing) => (result = filing));
    http
      .expectOne('/api/suggestions/s-1/issue')
      .flush({}, { status: 404, statusText: 'Not Found' });

    // Assert
    expect(result).toBeNull();
  });

  it('passes other filing status errors on', () => {
    // Arrange
    const { svc, http } = setup();
    let status = 0;

    // Act
    svc.filingStatus('s-1').subscribe({ error: (err) => (status = err.status) });
    http
      .expectOne('/api/suggestions/s-1/issue')
      .flush({}, { status: 500, statusText: 'Server Error' });

    // Assert
    expect(status).toBe(500);
  });

  it('encodes the id in the path', () => {
    // Arrange
    const { svc, http } = setup();

    // Act
    svc.detail('a/b').subscribe();

    // Assert
    http.expectOne('/api/suggestions/a%2Fb').flush({});
  });
});
