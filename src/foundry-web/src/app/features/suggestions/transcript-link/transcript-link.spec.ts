import { TestBed } from '@angular/core/testing';
import { Subject, of } from 'rxjs';
import { WorkerRunService } from '../../workers/worker-run.service';
import { TranscriptLinkComponent } from './transcript-link';

function setup(log: ReturnType<WorkerRunService['getLog']>) {
  TestBed.resetTestingModule();
  const getLog = vi.fn(() => log);
  TestBed.configureTestingModule({
    imports: [TranscriptLinkComponent],
    providers: [{ provide: WorkerRunService, useValue: { getLog } }],
  });
  const fixture = TestBed.createComponent(TranscriptLinkComponent);
  fixture.componentRef.setInput('workerRunId', 'run-1');
  fixture.componentRef.setInput('runRole', 'retrospective');
  fixture.detectChanges();
  document.body.appendChild(fixture.nativeElement);
  const el = fixture.nativeElement as HTMLElement;
  const button = el.querySelector<HTMLButtonElement>('.transcript-link')!;
  return { fixture, el, button, getLog };
}

function text(node: Element | null | undefined): string {
  return (node?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

describe('TranscriptLinkComponent', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('names the link by the run\'s role', () => {
    // Act
    const { fixture, button } = setup(of('line'));
    fixture.componentRef.setInput('runRole', 'postmortem');
    fixture.detectChanges();

    // Assert
    expect(text(button)).toBe('Post-mortem transcript');
  });

  it('names a vetting run\'s link as its transcript', () => {
    // Act
    const { fixture, button } = setup(of('line'));
    fixture.componentRef.setInput('runRole', 'vetting');
    fixture.detectChanges();

    // Assert
    expect(text(button)).toBe('Vetting transcript');
  });

  it('opens a modal with the run\'s transcript', () => {
    // Arrange
    const { fixture, el, button, getLog } = setup(of('first line\nsecond line'));

    // Act
    button.click();
    fixture.detectChanges();

    // Assert
    expect(getLog).toHaveBeenCalledWith('run-1');
    const dialog = el.querySelector('dialog')!;
    expect(dialog.open).toBe(true);
    expect(text(dialog.querySelector('h2'))).toBe('Audit transcript');
    expect(dialog.querySelector('fd-log-view')).not.toBeNull();
  });

  it('says the transcript was removed when retention pruned it', () => {
    // Arrange
    const { fixture, el, button } = setup(of(null));

    // Act
    button.click();
    fixture.detectChanges();

    // Assert
    expect(text(el.querySelector('.transcript-link__removed'))).toBe('Transcript removed');
  });

  it('shows a loading line until the transcript arrives', () => {
    // Arrange
    const { fixture, el, button } = setup(new Subject<string | null>());

    // Act
    button.click();
    fixture.detectChanges();

    // Assert
    expect(text(el.querySelector('dialog [role="status"]'))).toBe('Loading the transcript…');
  });

  it('closes and returns focus to the link', () => {
    // Arrange
    const { fixture, el, button } = setup(of('line'));
    button.click();
    fixture.detectChanges();

    // Act
    [...el.querySelectorAll<HTMLButtonElement>('dialog button')].find((b) => text(b) === 'Close')!.click();
    fixture.detectChanges();

    // Assert
    expect(el.querySelector('dialog')!.open).toBe(false);
    expect(document.activeElement).toBe(button);
  });
});
