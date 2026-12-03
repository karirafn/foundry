import { Component, input } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { buildWorkerRole } from '../../testing/worker-role-catalog.fixture';
import { WorkerRoleCard } from '../worker-role.service';
import { RoleListComponent } from './role-list';

const ROLES: WorkerRoleCard[] = [
  buildWorkerRole({
    name: 'a-very-long-role-name-that-keeps-going-without-any-break-opportunity-at-all',
    capability: 'restricted',
    verdictSchema: null,
  }),
  buildWorkerRole({ name: 'review', capability: 'full', model: 'claude-opus-4-1-20250805-with-a-long-suffix' }),
];

@Component({
  selector: 'fd-role-list-layout-host',
  imports: [RoleListComponent],
  template: `<div class="host" [style.width.px]="width()"><fd-role-list [roles]="roles" /></div>`,
})
class HostComponent {
  readonly width = input.required<number>();
  readonly roles = ROLES;
}

async function render(width: number): Promise<{ fixture: ComponentFixture<HostComponent>; host: HTMLElement }> {
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentRef.setInput('width', width);
  await fixture.whenStable();
  const host = (fixture.nativeElement as HTMLElement).querySelector('.host') as HTMLElement;
  return { fixture, host };
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('role list layout', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
  });

  it.each([390, 332])('has no horizontal overflow at %ipx with a long role name', async (width) => {
    const { host } = await render(width);
    const hostRight = host.getBoundingClientRect().right;

    const overflowing = Array.from(host.querySelectorAll('*'))
      .filter((el) => el.getBoundingClientRect().right > hostRight + 0.5)
      .map((el) => el.className);
    const list = host.querySelector('.role-list__list') as HTMLElement;

    expect(overflowing).toEqual([]);
    expect(list.scrollWidth).toBeLessThanOrEqual(list.clientWidth);
  });

  it('puts the capability pill on the title line at 390px', async () => {
    const { host } = await render(390);

    const side = getComputedStyle(host.querySelector('.role-list__status--side')!);
    const inlineTag = host.querySelector('.role-list__status--inline') as HTMLElement;

    expect(side.display).toBe('none');
    expect(getComputedStyle(inlineTag).display).not.toBe('none');
    expect(inlineTag.getBoundingClientRect().width).toBeGreaterThan(0);
  });

  it('keeps the capability pill in the side column on a wide list', async () => {
    const { host } = await render(800);

    expect(getComputedStyle(host.querySelector('.role-list__status--side')!).display).not.toBe('none');
    expect(getComputedStyle(host.querySelector('.role-list__status--inline')!).display).toBe('none');
  });

  it('renders the role name in the UI sans font at weight 600', async () => {
    const { host } = await render(800);

    const name = getComputedStyle(host.querySelector('.role-list__name')!);

    expect(name.fontFamily).not.toContain('JetBrains Mono');
    expect(name.fontWeight).toBe('600');
  });
});
