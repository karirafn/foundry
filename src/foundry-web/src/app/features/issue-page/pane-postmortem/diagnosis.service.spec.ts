import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { firstValueFrom } from 'rxjs';
import { DiagnosisLookup } from './diagnosis.model';
import { DiagnosisService } from './diagnosis.service';

function setup() {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { svc: TestBed.inject(DiagnosisService), http: TestBed.inject(HttpTestingController) };
}

describe('DiagnosisService', () => {
  it('returns a stored diagnosis as found', async () => {
    // Arrange
    const { svc, http } = setup();
    const result = firstValueFrom(svc.getDiagnosis('issue-1'));

    // Act
    http.expectOne('/api/issues/issue-1/diagnosis').flush({ category: 'scope', summary: 'Too big' });

    // Assert
    const lookup: DiagnosisLookup = await result;
    expect(lookup.kind === 'found' ? lookup.diagnosis.summary : null).toBe('Too big');
  });

  it('returns none on a 404', async () => {
    // Arrange
    const { svc, http } = setup();
    const result = firstValueFrom(svc.getDiagnosis('issue-1'));

    // Act
    http.expectOne('/api/issues/issue-1/diagnosis').flush(null, { status: 404, statusText: 'Not Found' });

    // Assert
    expect(await result).toEqual({ kind: 'none' });
  });

  it('returns failed on any other error', async () => {
    // Arrange
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { svc, http } = setup();
    const result = firstValueFrom(svc.getDiagnosis('issue-1'));

    // Act
    http.expectOne('/api/issues/issue-1/diagnosis').flush(null, { status: 500, statusText: 'Server Error' });

    // Assert
    expect(await result).toEqual({ kind: 'failed' });
  });
});
