/** The list an issue page was opened from; the breadcrumb leads back to it. */
export type IssueOrigin = 'board' | 'history';

/** The navigation state a list's row link carries to the issue page. */
export interface IssueOriginState {
  readonly origin: IssueOrigin;
}

export const BOARD_ORIGIN: IssueOriginState = { origin: 'board' };
export const HISTORY_ORIGIN: IssueOriginState = { origin: 'history' };

/** Reads the origin from a navigation's or the history entry's state; anything else is the Board. */
export function originOf(state: unknown): IssueOrigin {
  return typeof state === 'object' && state !== null && (state as { origin?: unknown }).origin === 'history'
    ? 'history'
    : 'board';
}
