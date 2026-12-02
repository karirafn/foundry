import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { IssuePreviewDialogComponent } from './issue-preview-dialog';
import { IssueDraft } from '../suggestion.model';

@Component({
  imports: [IssuePreviewDialogComponent],
  template: `<fd-issue-preview-dialog
    [open]="open()"
    [draft]="draft()"
    [submitting]="submitting()"
    [error]="error()"
    (confirmed)="confirmed.push($event)"
    (dismissed)="dismissals = dismissals + 1"
  />`,
})
class HostComponent {
  readonly open = signal(false);
  readonly draft = signal<IssueDraft | null>({ title: 'Cache the budget', body: 'Body text' });
  readonly submitting = signal(false);
  readonly error = signal<string | null>(null);
  readonly confirmed: IssueDraft[] = [];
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
    host: fixture.componentInstance,
    dialog: el.querySelector('dialog')!,
    title: el.querySelector<HTMLInputElement>('input')!,
    body: el.querySelector<HTMLTextAreaElement>('textarea')!,
    submit: el.querySelector<HTMLButtonElement>('button[type="submit"]')!,
    form: el.querySelector('form')!,
  };
}

function type(control: HTMLInputElement | HTMLTextAreaElement, value: string): void {
  control.value = value;
  control.dispatchEvent(new Event('input'));
}

describe('IssuePreviewDialogComponent', () => {
  it('opens seeded with the preview and caps the field lengths', async () => {
    // Act
    const { dialog, title, body } = await render();

    // Assert
    expect(dialog.open).toBe(true);
    expect(title.value).toBe('Cache the budget');
    expect(body.value).toBe('Body text');
    expect(title.getAttribute('maxlength')).toBe('256');
    expect(body.getAttribute('maxlength')).toBe('20000');
    expect(dialog.getAttribute('aria-labelledby')).toBe(dialog.querySelector('h2')!.id);
  });

  it('emits the edited draft, its title trimmed', async () => {
    // Arrange
    const { fixture, host, title, body, form } = await render();
    type(title, '  Edited title  ');
    type(body, 'Edited body');
    await fixture.whenStable();

    // Act
    form.dispatchEvent(new Event('submit'));

    // Assert
    expect(host.confirmed).toEqual([{ title: 'Edited title', body: 'Edited body' }]);
  });

  it('refuses an empty title', async () => {
    // Arrange
    const { fixture, host, title, submit, form } = await render();
    type(title, '   ');
    await fixture.whenStable();

    // Act
    form.dispatchEvent(new Event('submit'));

    // Assert
    expect(submit.disabled).toBe(true);
    expect(title.getAttribute('aria-invalid')).toBe('true');
    expect(host.confirmed).toEqual([]);
  });

  it('disables the submit button and shows the server error while it is reported', async () => {
    // Arrange
    const { fixture, host, submit } = await render();

    // Act
    host.submitting.set(true);
    await fixture.whenStable();
    const disabledWhileSubmitting = submit.disabled;
    host.submitting.set(false);
    host.error.set('The suggestion is no longer open.');
    await fixture.whenStable();

    // Assert
    expect(disabledWhileSubmitting).toBe(true);
    expect(fixture.nativeElement.querySelector('[role="alert"]').textContent?.trim()).toBe(
      'The suggestion is no longer open.',
    );
  });

  it('asks to be dismissed on Cancel and on Escape, but not while submitting', async () => {
    // Arrange
    const { fixture, host, dialog } = await render();
    const cancel = Array.from(dialog.querySelectorAll('button')).find(
      (b) => b.textContent?.trim() === 'Cancel',
    )!;

    // Act
    cancel.click();
    dialog.dispatchEvent(new Event('cancel', { cancelable: true }));
    host.submitting.set(true);
    await fixture.whenStable();
    dialog.dispatchEvent(new Event('cancel', { cancelable: true }));

    // Assert
    expect(host.dismissals).toBe(2);
  });
});
