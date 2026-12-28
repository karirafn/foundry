import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { describe, expect, it } from 'vitest';
import { TimelineLookup, TimelineService } from './timeline.service';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideZonelessChangeDetection(), provideHttpClient(), provideHttpClientTesting()],
  });
  return { service: TestBed.inject(TimelineService), http: TestBed.inject(HttpTestingController) };
}

describe('TimelineService', () => {
  it('reads int64 time buckets served as strings as numbers', () => {
    // Arrange
    const { service, http } = setup();
    let lookup: TimelineLookup | null = null;

    // Act
    service.getTimeline('f').subscribe((l) => (lookup = l));
    http.expectOne('/api/issues/f/timeline').flush({
      rounds: [],
      recordedSince: null,
      focusRunId: null,
      timeBuckets: { claudeWorking: '60000', foundryCode: '120000', waiting: 0, you: '30000', downtimeExcludedMs: '5000' },
    });

    // Assert
    expect(lookup).toEqual({
      kind: 'loaded',
      timeline: {
        rounds: [],
        recordedSince: null,
        focusRunId: null,
        timeBuckets: { claudeWorking: 60_000, foundryCode: 120_000, waiting: 0, you: 30_000, downtimeExcludedMs: 5_000 },
      },
    });
  });

  it('keeps absent time buckets null', () => {
    // Arrange
    const { service, http } = setup();
    let lookup: TimelineLookup | null = null;

    // Act
    service.getTimeline('f').subscribe((l) => (lookup = l));
    http.expectOne('/api/issues/f/timeline').flush({ rounds: [], recordedSince: null, focusRunId: null, timeBuckets: null });

    // Assert
    expect(lookup).toMatchObject({ kind: 'loaded', timeline: { timeBuckets: null } });
  });
});
