import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { EmptyStateComponent } from './empty-state';

@Component({
  imports: [EmptyStateComponent],
  template: `
    <fd-empty-state [title]="title" [detail]="detail()">
      <button type="button">Show all</button>
    </fd-empty-state>
  `,
})
class HostComponent {
  title = 'Nothing in flight';
  readonly detail = signal<string | undefined>('Add the label.');
}

function render() {
  TestBed.configureTestingModule({ imports: [HostComponent] });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.detectChanges();
  return fixture;
}

describe('EmptyStateComponent', () => {
  it('renders the title as a heading', () => {
    const el = render().nativeElement as HTMLElement;

    expect(el.querySelector('h2')?.textContent).toBe('Nothing in flight');
  });

  it('renders the detail line', () => {
    const el = render().nativeElement as HTMLElement;

    expect(el.querySelector('.empty-state__detail')?.textContent).toBe('Add the label.');
  });

  it('omits the detail line when there is none', () => {
    const fixture = render();
    fixture.componentInstance.detail.set(undefined);
    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).querySelector('.empty-state__detail')).toBeNull();
  });

  it('projects the action', () => {
    const el = render().nativeElement as HTMLElement;

    expect(el.querySelector('.empty-state button')?.textContent).toBe('Show all');
  });

  it('renders no icon', () => {
    const el = render().nativeElement as HTMLElement;

    expect(el.querySelector('svg')).toBeNull();
  });
});
