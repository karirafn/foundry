/**
 * Opens or closes a native `<dialog>` as a modal to match `open`, like `fd-confirm-dialog`:
 * `showModal()` traps focus, makes the page inert, and returns focus to the opener on close.
 */
export function syncModalDialog(dialog: HTMLDialogElement, open: boolean): void {
  if (open && !dialog.open) {
    // showModal() is missing in some non-browser environments (e.g. older jsdom).
    if (typeof dialog.showModal === 'function') {
      dialog.showModal();
    } else {
      dialog.setAttribute('open', '');
    }
  } else if (!open && dialog.open) {
    if (typeof dialog.close === 'function') {
      dialog.close();
    } else {
      dialog.removeAttribute('open');
    }
  }
}
