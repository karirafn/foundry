import { provideRouter } from '@angular/router';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { page } from 'vitest/browser';
import { IssueSummary } from '../../issues/issue.model';
import { BoardRowComponent } from '../board-row/board-row';
import { BoardBandComponent } from './board-band';

const ISSUE: IssueSummary = {
  id: 'i',
  issueNumber: 1000,
  title: 'An extremely long issue title that keeps going well past any row width '.repeat(6),
  state: 'review',
  repositorySlug: 'acme/api',
  detectedAt: '2026-01-01T00:00:00Z',
  url: 'https://github.com/acme/api/issues/1',
  stage: 'review',
  needsAction: false,
  awaitsDispatch: false,
  waitsOnBlockers: false,
  runKind: null,
  repositoryId: 'repo-1',
  enteredStateAt: '2026-01-01T00:00:00Z',
  round: 1,
};

@Component({
  selector: 'fd-board-band-layout-host',
  imports: [BoardBandComponent, BoardRowComponent],
  template: `<fd-board-band id="tinted" bandId="needs" label="Needs you" [tinted]="true">
      <fd-board-row [issue]="issue"><span rowLead>PR ready</span></fd-board-row>
    </fd-board-band>
    <fd-board-band id="plain" bandId="started" label="Started">
      <fd-board-row [issue]="issue"><span rowLead>implement</span></fd-board-row>
    </fd-board-band>`,
})
class HostComponent {
  readonly issue = ISSUE;
}

function render(): HTMLElement {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function box(el: HTMLElement, selector: string): DOMRect {
  return el.querySelector<HTMLElement>(selector)!.getBoundingClientRect();
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('board band alignment', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it('starts the first column of a tinted and an untinted band at one x position at 1440px', async () => {
    // Arrange
    await page.viewport(1440, 800);

    // Act
    const el = render();

    // Assert
    const tinted = box(el, '#tinted .board-row__lead').left;
    const plain = box(el, '#plain .board-row__lead').left;
    expect(Math.abs(tinted - plain)).toBeLessThanOrEqual(1);
    const rowTinted = box(el, '#tinted .board-row').left;
    const rowPlain = box(el, '#plain .board-row').left;
    expect(Math.abs(rowTinted - rowPlain)).toBeLessThanOrEqual(1);
  });

  it('gives the untinted band no inline padding at 390px', async () => {
    // Arrange
    await page.viewport(390, 800);

    // Act
    const el = render();

    // Assert
    const style = getComputedStyle(el.querySelector<HTMLElement>('#plain .board-band')!);
    expect([style.paddingLeft, style.paddingRight]).toEqual(['0px', '0px']);
  });

  it.each([360, 760, 1280, 1440])('does not overflow at %ipx', async (width) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render();

    // Assert
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
    expect(box(el, '#tinted .board-band').right).toBeLessThanOrEqual(width);
    expect(box(el, '#plain .board-band').right).toBeLessThanOrEqual(width);
  });
});
