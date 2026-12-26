import {
  ChangeDetectionStrategy,
  Component,
  ComponentRef,
  Directive,
  ElementRef,
  OnDestroy,
  inject,
  input,
} from '@angular/core';
import { Overlay, OverlayRef } from '@angular/cdk/overlay';
import { ComponentPortal } from '@angular/cdk/portal';

let _tooltipIdCounter = 0;

const TOOLTIP_PANEL_CLASS = 'fd-tooltip-panel';

@Component({
  selector: 'fd-tooltip-panel',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '{{ text() }}',
  host: {
    class: TOOLTIP_PANEL_CLASS,
    role: 'tooltip',
    '[id]': 'panelId()',
    style:
      'display: block; background: var(--fd-bg-card); border: 1px solid var(--fd-border-default); ' +
      'border-radius: var(--fd-radius-sm); color: var(--fd-text-primary); font-size: 0.75rem; ' +
      'padding: var(--fd-spacing-xs) var(--fd-spacing-sm); max-width: 16rem; ' +
      'box-shadow: 0 2px 8px rgb(0 0 0 / 0.3); word-wrap: break-word',
  },
})
export class TooltipPanelComponent {
  readonly text = input.required<string>();
  readonly panelId = input.required<string>();
}

@Directive({
  selector: '[fdTooltip]',
  standalone: true,
  host: {
    '(mouseenter)': 'onMouseenter($event)',
    '(mouseleave)': 'onMouseleave($event)',
    '(focus)': 'onFocus()',
    '(blur)': 'onBlur()',
    '(pointerenter)': 'onPointerenter($event)',
    '(pointerdown)': 'onPointerdown($event)',
    '(pointercancel)': 'onPointercancel($event)',
  },
})
export class TooltipDirective implements OnDestroy {
  readonly fdTooltip = input<string | null>(null);
  /** Ignores touch: a tap neither toggles the panel nor opens it through the compatibility mouseenter. */
  readonly fdTooltipMouseOnly = input<boolean>(false);

  private readonly _overlay = inject(Overlay);
  private readonly _el = inject<ElementRef<HTMLElement>>(ElementRef);

  private _overlayRef: OverlayRef | null = null;
  private _panelRef: ComponentRef<TooltipPanelComponent> | null = null;
  private _tooltipId = `fd-tooltip-${++_tooltipIdCounter}`;
  private _escapeListener: ((e: KeyboardEvent) => void) | null = null;
  // A tap is followed by a compatibility mouseenter; this marks it so a mouse-only tooltip skips it.
  private _touched = false;

  protected onMouseenter(_event: MouseEvent): void {
    if (this.fdTooltipMouseOnly() && this._touched) {
      return;
    }
    this._show();
  }

  protected onMouseleave(event: MouseEvent): void {
    // Stay open while the pointer moves from the trigger onto the tooltip panel.
    const panelEl: HTMLElement | undefined = this._panelRef?.location.nativeElement;
    if (panelEl && event.relatedTarget instanceof Node && panelEl.contains(event.relatedTarget)) {
      return;
    }
    this._hide();
  }

  protected onFocus(): void {
    this._show();
  }

  protected onBlur(): void {
    this._hide();
  }

  protected onPointerenter(event: PointerEvent): void {
    this._touched = event.pointerType === 'touch';
  }

  protected onPointerdown(event: PointerEvent): void {
    this._touched = event.pointerType === 'touch';
    if (event.pointerType !== 'touch' || this.fdTooltipMouseOnly()) {
      return;
    }
    if (this._panelRef) {
      this._hide();
    } else {
      this._show();
    }
  }

  protected onPointercancel(event: PointerEvent): void {
    if (event.pointerType !== 'touch' || this.fdTooltipMouseOnly() || !this._panelRef) {
      return;
    }
    this._hide();
  }

  ngOnDestroy(): void {
    this._destroyOverlay();
  }

  private _show(): void {
    const text = this.fdTooltip();
    if (!text) {
      return;
    }

    if (this._panelRef) {
      return;
    }

    this._createOverlay();

    const panelRef = this._overlayRef!.attach(new ComponentPortal(TooltipPanelComponent));
    panelRef.setInput('text', text);
    panelRef.setInput('panelId', this._tooltipId);
    panelRef.changeDetectorRef.detectChanges();

    // Stay open while the pointer moves from the trigger onto the panel (WCAG 1.4.13).
    panelRef.location.nativeElement.addEventListener('mouseleave', (e: MouseEvent) => {
      if (
        e.relatedTarget instanceof Node &&
        this._el.nativeElement.contains(e.relatedTarget)
      ) {
        return;
      }
      this._hide();
    });

    this._panelRef = panelRef;

    this._el.nativeElement.setAttribute('aria-describedby', this._tooltipId);

    this._escapeListener = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        this._hide();
      }
    };
    document.addEventListener('keydown', this._escapeListener);
  }

  private _hide(): void {
    this._el.nativeElement.removeAttribute('aria-describedby');

    if (this._escapeListener) {
      document.removeEventListener('keydown', this._escapeListener);
      this._escapeListener = null;
    }

    if (this._panelRef) {
      this._overlayRef?.detach();
      this._panelRef = null;
    }
  }

  private _createOverlay(): void {
    if (this._overlayRef) {
      return;
    }

    const positionStrategy = this._overlay
      .position()
      .flexibleConnectedTo(this._el.nativeElement)
      .withPositions([
        // Prefer above.
        {
          originX: 'center',
          originY: 'top',
          overlayX: 'center',
          overlayY: 'bottom',
          offsetY: -8,
        },
        // Flip below.
        {
          originX: 'center',
          originY: 'bottom',
          overlayX: 'center',
          overlayY: 'top',
          offsetY: 8,
        },
      ])
      .withFlexibleDimensions(false)
      .withViewportMargin(8);

    this._overlayRef = this._overlay.create({
      positionStrategy,
      scrollStrategy: this._overlay.scrollStrategies.reposition(),
      maxWidth: '16rem',
    });
  }

  private _destroyOverlay(): void {
    this._hide();
    if (this._overlayRef) {
      this._overlayRef.dispose();
      this._overlayRef = null;
    }
  }
}
