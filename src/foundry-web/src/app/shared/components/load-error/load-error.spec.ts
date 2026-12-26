import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { LoadErrorComponent } from './load-error';

@Component({
  imports: [LoadErrorComponent],
  template: `<fd-load-error [message]="message()" (retry)="retries = retries + 1" />`,
})
class HostComponent {
  readonly message = signal("Couldn't load the board.");
  retries = 0;
}

function render() {
  TestBed.configureTestingModule({ imports: [HostComponent] });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.detectChanges();
  return fixture;
}

describe('LoadErrorComponent', () => {
  it('renders the message in an alert', () => {
    const el = render().nativeElement as HTMLElement;

    const alert = el.querySelector('[role="alert"]');
    expect(alert?.textContent).toContain("Couldn't load the board.");
  });

  it('updates when the message changes', () => {
    const fixture = render();
    fixture.componentInstance.message.set("Couldn't load history.");
    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).querySelector('.load-error__message')?.textContent).toBe(
      "Couldn't load history.",
    );
  });

  it('hides the icon from assistive technology', () => {
    const el = render().nativeElement as HTMLElement;

    expect(el.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
  });

  it('emits retry when Retry is clicked', () => {
    const fixture = render();
    const button = (fixture.nativeElement as HTMLElement).querySelector('button') as HTMLButtonElement;

    button.click();

    expect(button.textContent?.trim()).toBe('Retry');
    expect(fixture.componentInstance.retries).toBe(1);
  });
});
