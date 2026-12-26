import { Component, input } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PackageSource } from '../package-source.model';
import { PackageSourceListComponent } from './package-source-list';

const LONG_URL = `https://nuget.example.com/${'very-long-feed-segment-'.repeat(8)}index.json`;
const REPOSITORIES = Array.from({ length: 6 }, (_, i) => ({
  id: `repo-${i}`,
  slug: `acme/customer-projects/regional-infrastructure-monitoring-platform-${i}`,
}));

const SOURCES: PackageSource[] = [
  {
    id: 's1',
    url: LONG_URL,
    repositories: REPOSITORIES,
    status: { kind: 'unreadable', httpStatus: 401, reason: 'service index returned 401 from the upstream feed' },
    lastCheckedAt: '2026-11-16T10:00:00Z',
    credential: { username: 'ci-reader-with-a-long-username', updatedAt: '2026-11-16T09:00:00Z' },
    unreachable: null,
  },
  {
    id: 's2',
    url: 'https://nuget.example.org/v3/index.json',
    repositories: REPOSITORIES.slice(0, 1),
    status: { kind: 'reachableViaAccount', accountName: 'acme-bot', host: 'gitlab.example.com' },
    lastCheckedAt: '2026-11-16T10:00:00Z',
    credential: null,
    unreachable: { since: '2026-11-16T09:35:00Z', reason: 'probe timed out', blocksAt: '2026-11-16T10:35:00Z' },
  },
];

@Component({
  selector: 'fd-package-source-list-layout-host',
  imports: [PackageSourceListComponent],
  template: `<div class="host" [style.width.px]="width()"><fd-package-source-list [sources]="sources" /></div>`,
})
class HostComponent {
  readonly width = input.required<number>();
  readonly sources = SOURCES;
}

async function render(width: number): Promise<{ fixture: ComponentFixture<HostComponent>; host: HTMLElement }> {
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentRef.setInput('width', width);
  await fixture.whenStable();
  const host = (fixture.nativeElement as HTMLElement).querySelector('.host') as HTMLElement;
  return { fixture, host };
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('package source list layout', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
  });

  // 332px is the list width inside a 390px viewport after the settings and section padding.
  it.each([390, 332])('has no horizontal overflow at %ipx with a long URL, a problem block and an unreachable line', async width => {
    // Arrange
    const { host } = await render(width);
    const hostRight = host.getBoundingClientRect().right;

    // Act
    const overflowing = Array.from(host.querySelectorAll('*'))
      .filter(el => el.getBoundingClientRect().right > hostRight + 0.5)
      .map(el => el.className);
    const list = host.querySelector('.package-source-list__list') as HTMLElement;

    // Assert
    expect(host.querySelectorAll('.package-source-list__problem').length).toBe(1);
    expect(host.querySelectorAll('.package-source-list__grace').length).toBe(1);
    expect(overflowing).toEqual([]);
    expect(list.scrollWidth).toBeLessThanOrEqual(list.clientWidth);
  });

  it('moves the status tag onto the title line at 390px', async () => {
    // Arrange
    const { host } = await render(390);

    // Act
    const side = getComputedStyle(host.querySelector('.package-source-list__status--side')!);
    const inlineTag = host.querySelector('.package-source-list__status--inline') as HTMLElement;

    // Assert
    expect(side.display).toBe('none');
    expect(getComputedStyle(inlineTag).display).not.toBe('none');
    expect(inlineTag.getBoundingClientRect().width).toBeGreaterThan(0);
  });

  it('keeps the status tag in the side column on a wide list', async () => {
    // Arrange
    const { host } = await render(800);

    // Act
    const side = getComputedStyle(host.querySelector('.package-source-list__status--side')!);
    const inline = getComputedStyle(host.querySelector('.package-source-list__status--inline')!);

    // Assert
    expect(side.display).not.toBe('none');
    expect(inline.display).toBe('none');
  });

  it('sizes the icon inside each icon button to 15px', async () => {
    // Arrange
    const { host } = await render(800);

    // Act
    const icons = Array.from(host.querySelectorAll<SVGElement>('.package-source-list__icon-btn svg')).map(svg => {
      const box = svg.getBoundingClientRect();
      return [box.width, box.height];
    });

    // Assert
    expect(icons.length).toBeGreaterThan(0);
    for (const size of icons) {
      expect(size).toEqual([15, 15]);
    }
  });
});
