import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { DismissDialogComponent } from './dismiss-dialog';

@Component({
  imports: [DismissDialogComponent],
  template: `<fd-dismiss-dialog
    [open]="open()"
    suggestionTitle="Cache the budget"
    [submitting]="submitting()"
    [error]="error()"
    (confirmed)="confirmed.push($event)"
    (dismissed)="dismissals = dismissals + 1"
  />`,
})
class HostComponent {
  readonly open = signal(false);
  readonly submitting = signal(false);
  readonly error = signal<string | null>(null);
  readonly confirmed: string[] = [];
  dismissals = 0;
}

async function render() {
  const fixture = TestBed.createComponent(HostComponent);
  document.body.appendChild(fixture.nativeElement);
  fixture.componentInstance.open.set(true);
  await fixture.whenStable();
  const el = fixture.nativeElement as HTMLElement;
  return {
    fixture,
    el,
    host: fixture.componentInstance,
    dialog: el.querySelector('dialog')!,
    reason: el.querySelector<HTMLTextAreaElement>('textarea')!,
    form: el.querySelector('form')!,
  };
}

function type(control: HTMLTextAreaElement, value: string): void {
  control.value = value;
  control.dispatchEvent(new Event('input'));
}

describe('DismissDialogComponent', () => {
  it('opens with a labelled, required reason capped at 300 characters', async () => {
    // Act
    const { dialog, reason, el } = await render();

    // Assert
    expect(dialog.open).toBe(true);
    expect(reason.required).toBe(true);
    expect(reason.getAttribute('maxlength')).toBe('300');
    expect(el.querySelector(`label[for="${reason.id}"]`)?.textContent).toContain('Reason');
  });

  it('refuses a blank reason and says why', async () => {
    // Arrange
    const { fixture, host, reason, form, el } = await render();
    type(reason, '    ');

    // Act
    form.dispatchEvent(new Event('submit'));
    await fixture.whenStable();

    // Assert
    expect(host.confirmed).toEqual([]);
    expect(reason.getAttribute('aria-invalid')).toBe('true');
    expect(el.textContent).toContain('Enter a reason.');
  });

  it('emits the trimmed reason', async () => {
    // Arrange
    const { host, reason, form } = await render();
    type(reason, '  Already covered by #12  ');

    // Act
    form.dispatchEvent(new Event('submit'));

    // Assert
    expect(host.confirmed).toEqual(['Already covered by #12']);
  });

  it('accepts a reason of exactly 300 characters', async () => {
    // Arrange
    const { host, reason, form } = await render();
    const text = 'x'.repeat(300);
    type(reason, text);

    // Act
    form.dispatchEvent(new Event('submit'));

    // Assert
    expect(host.confirmed).toEqual([text]);
  });

  it('shows the server error', async () => {
    // Arrange
    const { fixture, host, el } = await render();

    // Act
    host.error.set('This suggestion is no longer open.');
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('[role="alert"]')?.textContent?.trim()).toBe(
      'This suggestion is no longer open.',
    );
  });

  it('starts empty each time it opens', async () => {
    // Arrange
    const { fixture, host, reason } = await render();
    type(reason, 'Draft');
    host.open.set(false);
    await fixture.whenStable();

    // Act
    host.open.set(true);
    await fixture.whenStable();

    // Assert
    expect(reason.value).toBe('');
  });

  it('asks to be dismissed on Escape unless a request is in flight', async () => {
    // Arrange
    const { fixture, host, dialog } = await render();

    // Act
    dialog.dispatchEvent(new Event('cancel', { cancelable: true }));
    host.submitting.set(true);
    await fixture.whenStable();
    dialog.dispatchEvent(new Event('cancel', { cancelable: true }));

    // Assert
    expect(host.dismissals).toBe(1);
  });
});
