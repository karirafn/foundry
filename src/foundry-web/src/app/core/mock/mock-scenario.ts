import { InjectionToken, inject } from '@angular/core';
import { BROWSER_LOCATION } from '../services/sign-in-redirect.service';

/**
 * Which fixture set mock mode serves for the issue requests: `populated` answers them, `empty` with no issues,
 * `loading` never answers them, and `error` answers them with a 500.
 */
export type MockScenario = 'populated' | 'empty' | 'loading' | 'error';

const SCENARIOS: readonly MockScenario[] = ['populated', 'empty', 'loading', 'error'];

/** Reads the `mock` query parameter; an absent or unknown value serves the populated set. */
export function parseMockScenario(search: string): MockScenario {
  const value = new URLSearchParams(search).get('mock');
  return SCENARIOS.find((scenario) => scenario === value) ?? 'populated';
}

/** Read from the first URL and held for the session, so navigating away from `?mock=…` keeps the scenario. */
export const MOCK_SCENARIO = new InjectionToken<MockScenario>('MockScenario', {
  providedIn: 'root',
  factory: () => parseMockScenario(inject(BROWSER_LOCATION).search),
});
