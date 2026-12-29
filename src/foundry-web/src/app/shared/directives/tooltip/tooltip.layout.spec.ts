import { Component, ChangeDetectionStrategy } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { page } from 'vitest/browser';
import { TooltipDirective } from './tooltip.directive';

@Component({
  selector: 'fd-tooltip-layout-host',
  imports: [TooltipDirective],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<div style="padding: 200px 0 0">
    <button id="mid" type="button" fdTooltip="Tooltip content" style="margin-left: 100px">Trigger</button>
    <button id="left" type="button" fdTooltip="A longer tooltip label that wraps" style="position: absolute; left: 0; top: 200px">L</button>
    <button id="right" type="button" fdTooltip="A longer tooltip label that wraps" style="position: absolute; right: 0; top: 200px">R</button>
  </div>`,
})
class HostComponent {}

function render(): { trigger: (id: string) => HTMLElement; fixture: ReturnType<typeof TestBed.createComponent<HostComponent>> } {
  const fixture = TestBed.createComponent(HostComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, trigger: (id) => el.querySelector<HTMLElement>(`#${id}`)! };
}

function panelRect(): DOMRect {
  return document.querySelector('.fd-tooltip-panel')!.getBoundingClientRect();
}

async function settle(): Promise<void> {
  await new Promise<void>((r) => requestAnimationFrame(() => requestAnimationFrame(() => r())));
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('fdTooltip layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => {
    TestBed.resetTestingModule();
    await page.viewport(original.width, original.height);
  });

  it('centres the panel 8px above the trigger', async () => {
    // Arrange
    await page.viewport(1280, 800);
    const { trigger } = render();
    const t = trigger('mid');

    // Act
    t.dispatchEvent(new MouseEvent('mouseenter'));
    await settle();

    // Assert
    const p = panelRect();
    const r = t.getBoundingClientRect();
    expect(p.width).toBeGreaterThan(0);
    expect(p.height).toBeGreaterThan(0);
    expect(Math.abs(p.left + p.width / 2 - (r.left + r.width / 2))).toBeLessThanOrEqual(1);
    expect(Math.abs(r.top - p.bottom - 8)).toBeLessThanOrEqual(0.5);
  });

  it.each(['left', 'right'])('keeps the panel inside a 390px viewport next to the %s edge', async (id) => {
    // Arrange
    await page.viewport(390, 800);
    const { trigger } = render();

    // Act
    trigger(id).dispatchEvent(new MouseEvent('mouseenter'));
    await settle();

    // Assert
    const p = panelRect();
    expect(p.width).toBeGreaterThan(0);
    expect(p.left).toBeGreaterThanOrEqual(0);
    expect(p.right).toBeLessThanOrEqual(390);
  });

  it('shows again after it was shown and hidden', async () => {
    // Arrange
    await page.viewport(1280, 800);
    const { trigger } = render();
    const t = trigger('mid');
    t.dispatchEvent(new MouseEvent('mouseenter'));
    await settle();
    t.dispatchEvent(new MouseEvent('mouseleave'));
    await settle();
    expect(document.querySelector('.fd-tooltip-panel')).toBeNull();

    // Act
    t.dispatchEvent(new MouseEvent('mouseenter'));
    await settle();

    // Assert
    expect(panelRect().width).toBeGreaterThan(0);
  });
});
