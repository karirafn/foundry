import { TestBed } from '@angular/core/testing';
import { LoadErrorComponent } from './load-error';

function render(message: string) {
  const fixture = TestBed.createComponent(LoadErrorComponent);
  fixture.componentRef.setInput('message', message);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { el, button: el.querySelector('button') as HTMLElement };
}

// Runs in a real browser (test-layout target).
describe('load error layout', () => {
  it('keeps Retry the same size when the message wraps', () => {
    const short = render("Couldn't load the board.").button.getBoundingClientRect();
    const long = render("Couldn't load the board. ".repeat(40));

    const wrapped = long.button.getBoundingClientRect();
    expect(wrapped.width).toBe(short.width);
    expect(wrapped.height).toBe(short.height);
  });

  it('places Retry to the right of the message', () => {
    const { el, button } = render("Couldn't load history.");

    const message = el.querySelector('.load-error__message')!.getBoundingClientRect();
    expect(button.getBoundingClientRect().left).toBeGreaterThanOrEqual(message.right);
  });
});
