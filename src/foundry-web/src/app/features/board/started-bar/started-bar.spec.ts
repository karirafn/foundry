import { ComponentFixture, TestBed } from '@angular/core/testing';
import { StartedBarComponent } from './started-bar';

function render(needs: number, started: number, queue: number): HTMLElement {
  const fixture: ComponentFixture<StartedBarComponent> = TestBed.createComponent(StartedBarComponent);
  fixture.componentRef.setInput('needs', needs);
  fixture.componentRef.setInput('started', started);
  fixture.componentRef.setInput('queue', queue);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function text(el: HTMLElement): string {
  return el.querySelector('.started-bar__text')!.textContent!.replace(/\s+/g, ' ').trim();
}

function segments(el: HTMLElement): string[] {
  return [...el.querySelectorAll<HTMLElement>('.started-bar__segment')].map(
    (s) => `${s.className.replace('started-bar__segment ', '')}:${s.style.flexGrow}`,
  );
}

describe('StartedBarComponent', () => {
  it('counts Needs you and Started as started and adds Queue to the total', () => {
    const el = render(2, 3, 7);

    expect(text(el)).toBe('5 of 12 started, 2 need you');
    expect(segments(el)).toEqual([
      'started-bar__segment--needs:2',
      'started-bar__segment--started:3',
      'started-bar__segment--queue:7',
    ]);
  });

  it('hides the segments from assistive technology and adds no live region', () => {
    const el = render(2, 3, 7);

    expect(el.querySelector('.started-bar__track')!.getAttribute('aria-hidden')).toBe('true');
    expect(el.querySelector('[aria-live], [role="status"]')).toBeNull();
  });

  it('says "needs you" for one issue', () => {
    expect(text(render(1, 5, 0))).toBe('6 of 6 started, 1 needs you');
  });

  it('omits the needs-you suffix at zero', () => {
    const el = render(0, 8, 21);

    expect(text(el)).toBe('8 of 29 started');
    expect(el.querySelector('.sr-only')).toBeNull();
  });

  it('shows one Queue segment when nothing has started', () => {
    const el = render(0, 0, 12);

    expect(text(el)).toBe('0 of 12 started');
    expect(segments(el)).toEqual(['started-bar__segment--queue:12']);
  });

  it('has no Queue segment when everything has started', () => {
    expect(segments(render(1, 5, 0))).toEqual([
      'started-bar__segment--needs:1',
      'started-bar__segment--started:5',
    ]);
  });

  it('is one full segment for one issue', () => {
    expect(segments(render(0, 1, 0))).toEqual(['started-bar__segment--started:1']);
  });
});
