import { IStreamResult, IStreamSubscriber, ISubscription } from '@microsoft/signalr';
import { HubTransport } from '../services/hub-connection';
import { MOCK_SILENT_AGENT_ACTIVITY } from './mock-fixtures';
import { CurrentWorkerActivity, GET_CURRENT_ACTIVITY } from '../services/worker-signalr.service';

const CURRENT_ACTIVITY: CurrentWorkerActivity = {
  workerActivities: [],
  agentActivities: [MOCK_SILENT_AGENT_ACTIVITY],
};

/** A stream with nothing to send: it completes as soon as it is subscribed. */
class EmptyStream<T> implements IStreamResult<T> {
  subscribe(subscriber: IStreamSubscriber<T>): ISubscription<T> {
    subscriber.complete();
    return { dispose: () => {} };
  }
}

/**
 * A hub that connects at once and never pushes, so the connection gate opens and the pages render from the HTTP
 * fixtures. Handlers are accepted and never called.
 */
export class MockHubTransport implements HubTransport {
  on(): void {}

  off(): void {}

  stream<T>(): IStreamResult<T> {
    return new EmptyStream<T>();
  }

  invoke<T>(methodName: string): Promise<T> {
    return Promise.resolve((methodName === GET_CURRENT_ACTIVITY ? CURRENT_ACTIVITY : undefined) as T);
  }

  start(): Promise<void> {
    return Promise.resolve();
  }

  onclose(): void {}
}
