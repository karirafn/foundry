import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { SkeletonComponent } from './skeleton';

@Component({
  imports: [SkeletonComponent],
  template: `<fd-skeleton label="Loading the board…" [variant]="variant()" [count]="count()" [largeCount]="large()" />`,
})
class HostComponent {
  readonly variant = signal<'list' | 'tile'>('list');
  readonly count = signal(5);
  readonly large = signal(0);
}

function render() {
  TestBed.configureTestingModule({ imports: [HostComponent] });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.detectChanges();
  return fixture;
}

describe('SkeletonComponent', () => {
  it('is a busy status region with a visually hidden label', () => {
    const el = render().nativeElement as HTMLElement;

    const status = el.querySelector('[role="status"]')!;
    expect(status.getAttribute('aria-busy')).toBe('true');
    expect(status.querySelector('.sr-only')?.textContent).toBe('Loading the board…');
  });

  it('renders a list row per count, each with three bars', () => {
    const el = render().nativeElement as HTMLElement;

    const rows = el.querySelectorAll('.skeleton__item');
    expect(rows.length).toBe(5);
    expect(rows[0].querySelectorAll('.skeleton__bar').length).toBe(3);
  });

  it('hides the placeholder rows from assistive technology', () => {
    const el = render().nativeElement as HTMLElement;

    expect(el.querySelector('.skeleton__item')?.getAttribute('aria-hidden')).toBe('true');
  });

  it('renders small tiles and then large tiles in the tile variant', () => {
    const fixture = render();
    fixture.componentInstance.variant.set('tile');
    fixture.componentInstance.count.set(4);
    fixture.componentInstance.large.set(3);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    expect(el.querySelectorAll('.skeleton__tiles--small .skeleton__tile').length).toBe(4);
    expect(el.querySelectorAll('.skeleton__tiles--large .skeleton__tile').length).toBe(3);
    expect(el.querySelector('.skeleton__bar')).toBeNull();
  });

  it('omits the large tiles when there are none', () => {
    const fixture = render();
    fixture.componentInstance.variant.set('tile');
    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).querySelector('.skeleton__tiles--large')).toBeNull();
  });
});
