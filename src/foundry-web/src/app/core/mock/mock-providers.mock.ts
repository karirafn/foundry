import { Provider } from '@angular/core';
import { HttpBackend } from '@angular/common/http';
import { HUB_TRANSPORT_FACTORY, HubTransport } from '../services/hub-connection';
import { MockHttpBackend } from './mock-http-backend';
import { MockHubTransport } from './mock-hub-transport';

/** Replaces `mock-providers.ts` under `ng serve --configuration mock`: every request and hub is answered locally. */
export const MOCK_PROVIDERS: Provider[] = [
  MockHttpBackend,
  { provide: HttpBackend, useExisting: MockHttpBackend },
  { provide: HUB_TRANSPORT_FACTORY, useValue: (): HubTransport => new MockHubTransport() },
];
