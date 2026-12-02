import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { firstValueFrom } from 'rxjs';
import { AuditScheduleService } from './audit-schedule.service';

function setup() {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { svc: TestBed.inject(AuditScheduleService), http: TestBed.inject(HttpTestingController) };
}

describe('AuditScheduleService', () => {
  it('reads the schedule', async () => {
    // Arrange
    const { svc, http } = setup();
    const result = firstValueFrom(svc.schedule());

    // Act
    http.expectOne('/api/retrospective/schedule').flush({ running: true, lastAudit: null });

    // Assert
    expect((await result)?.running).toBe(true);
  });

  it('returns null when the schedule cannot be loaded', async () => {
    // Arrange
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { svc, http } = setup();
    const result = firstValueFrom(svc.schedule());

    // Act
    http.expectOne('/api/retrospective/schedule').flush(null, { status: 500, statusText: 'Server Error' });

    // Assert
    expect(await result).toBeNull();
  });

  it('reports a started audit', async () => {
    // Arrange
    const { svc, http } = setup();
    const result = firstValueFrom(svc.runNow());

    // Act
    const req = http.expectOne('/api/retrospective/run');
    req.flush({ auditId: 'a' }, { status: 202, statusText: 'Accepted' });

    // Assert
    expect(req.request.method).toBe('POST');
    expect(await result).toEqual({ kind: 'started' });
  });

  it('carries the problem detail of a 409', async () => {
    // Arrange — the body ErrorProblemExtensions.ToProblem writes for RetrospectiveErrors.AuditRunning.
    const { svc, http } = setup();
    const result = firstValueFrom(svc.runNow());

    // Act
    http.expectOne('/api/retrospective/run').flush(
      { title: 'Conflict', detail: 'An audit is already running; a new one can start once it ends.' },
      { status: 409, statusText: 'Conflict' },
    );

    // Assert
    expect(await result).toEqual({
      kind: 'refused',
      detail: 'An audit is already running; a new one can start once it ends.',
    });
  });

  it('says it failed on any other error', async () => {
    // Arrange
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { svc, http } = setup();
    const result = firstValueFrom(svc.runNow());

    // Act
    http.expectOne('/api/retrospective/run').flush(null, { status: 500, statusText: 'Server Error' });

    // Assert
    expect(await result).toEqual({ kind: 'refused', detail: 'Failed to start the audit' });
  });
});
