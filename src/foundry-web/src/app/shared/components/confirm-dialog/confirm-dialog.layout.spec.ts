import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ConfirmDialogComponent } from './confirm-dialog';

@Component({
  selector: 'fd-confirm-dialog-layout-host',
  imports: [ConfirmDialogComponent],
  template: `<fd-confirm-dialog
    [open]="true"
    title="Allow reverted files?"
    message="The run publishes without the reverted files."
    confirmLabel="Allow"
    [destructive]="destructive()"
    [confirmDisabled]="confirmDisabled()"
  />`,
})
class HostComponent {
  readonly destructive = signal(false);
  readonly confirmDisabled = signal(false);
}

interface Buttons {
  readonly cancel: HTMLButtonElement;
  readonly confirm: HTMLButtonElement;
}

function render(options: { destructive?: boolean; confirmDisabled?: boolean } = {}): Buttons {
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentInstance.destructive.set(options.destructive ?? false);
  fixture.componentInstance.confirmDisabled.set(options.confirmDisabled ?? false);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return {
    cancel: el.querySelector<HTMLButtonElement>('.confirm-dialog__cancel')!,
    confirm: el.querySelector<HTMLButtonElement>('.confirm-dialog__confirm')!,
  };
}

function tokenColour(token: string): string {
  const probe = document.createElement('span');
  probe.style.color = `var(${token})`;
  document.body.appendChild(probe);
  const colour = getComputedStyle(probe).color;
  probe.remove();
  return colour;
}

const transparent = 'rgba(0, 0, 0, 0)';

// Runs in a real browser (test-layout target); computed styles need the compiled stylesheet.
describe('confirm dialog buttons', () => {
  afterEach(() => document.querySelectorAll('dialog[open]').forEach((d) => (d as HTMLDialogElement).close()));

  it('shows Cancel as a normal button', () => {
    // Act
    const { cancel } = render();

    // Assert
    const style = getComputedStyle(cancel);
    expect(style.backgroundColor).toBe(transparent);
    expect(style.borderTopColor).toBe(tokenColour('--fd-border-control'));
    expect(style.color).toBe(tokenColour('--fd-text-primary'));
  });

  it('fills the confirm button as the primary action', () => {
    // Act
    const { confirm } = render();

    // Assert
    const style = getComputedStyle(confirm);
    expect(style.backgroundColor).toBe(tokenColour('--fd-text-link'));
    expect(style.color).toBe(tokenColour('--fd-bg-page'));
  });

  it('shows a destructive confirm button as danger, without the primary fill', () => {
    // Act
    const { confirm } = render({ destructive: true });

    // Assert
    const style = getComputedStyle(confirm);
    expect(style.backgroundColor).toBe(transparent);
    expect(style.borderTopColor).toBe(tokenColour('--fd-text-error'));
    expect(style.color).toBe(tokenColour('--fd-text-error'));
  });

  it.each([false, true])('shows a disabled confirm button in the disabled tokens (destructive: %s)', (destructive) => {
    // Act
    const { confirm } = render({ destructive, confirmDisabled: true });

    // Assert
    const style = getComputedStyle(confirm);
    expect(style.backgroundColor).toBe(tokenColour('--fd-border-muted'));
    expect(style.borderTopColor).toBe(tokenColour('--fd-border-default'));
    expect(style.color).toBe(tokenColour('--fd-text-secondary'));
  });

  it('starts focus on Cancel', () => {
    // Act
    const { cancel } = render();

    // Assert
    expect(document.activeElement).toBe(cancel);
  });
});
