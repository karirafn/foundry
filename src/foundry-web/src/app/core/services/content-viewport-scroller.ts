import { DOCUMENT, ViewportScroller } from '@angular/common';
import { Injectable, inject } from '@angular/core';

/** The shell's scrolling region: the window stays still while `main.app-content` scrolls. */
export const APP_CONTENT_SELECTOR = 'main.app-content';

/**
 * The router's scroller for this shell, which scrolls `main.app-content` rather than the window, so
 * in-memory scroll restoration puts a list back where it was on Back and a new page at its top.
 */
@Injectable()
export class ContentViewportScroller implements ViewportScroller {
  private readonly _document = inject(DOCUMENT);
  private _offset: () => [number, number] = () => [0, 0];

  setOffset(offset: [number, number] | (() => [number, number])): void {
    this._offset = Array.isArray(offset) ? () => offset : offset;
  }

  getScrollPosition(): [number, number] {
    const content = this._content();
    return content === null ? [0, 0] : [content.scrollLeft, content.scrollTop];
  }

  scrollToPosition(position: [number, number], options?: ScrollOptions): void {
    this._content()?.scrollTo({ ...options, left: position[0], top: position[1] });
  }

  scrollToAnchor(anchor: string, options?: ScrollOptions): void {
    const content = this._content();
    const target = this._document.getElementById(anchor) ?? this._document.getElementsByName(anchor)[0] ?? null;
    if (content === null || target === null) {
      return;
    }
    const [left, top] = this._offset();
    const box = target.getBoundingClientRect();
    const frame = content.getBoundingClientRect();
    content.scrollTo({
      ...options,
      left: content.scrollLeft + box.left - frame.left - left,
      top: content.scrollTop + box.top - frame.top - top,
    });
  }

  setHistoryScrollRestoration(scrollRestoration: 'auto' | 'manual'): void {
    const history = this._document.defaultView?.history;
    if (history !== undefined) {
      history.scrollRestoration = scrollRestoration;
    }
  }

  private _content(): HTMLElement | null {
    return this._document.querySelector<HTMLElement>(APP_CONTENT_SELECTOR);
  }
}
