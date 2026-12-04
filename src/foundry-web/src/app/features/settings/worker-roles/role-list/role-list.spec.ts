import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RoleListComponent } from './role-list';
import {
  buildImplementRole,
  buildLanguageRule,
  buildLanguageSkill,
  buildWorkerRole,
} from '../../testing/worker-role-catalog.fixture';
import { WorkerRoleCard } from '../worker-role.service';

function render(roles: readonly WorkerRoleCard[]): HTMLElement {
  TestBed.configureTestingModule({ imports: [RoleListComponent], providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(RoleListComponent);
  fixture.componentRef.setInput('roles', roles);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function renderOne(overrides: Partial<WorkerRoleCard> = {}): HTMLElement {
  return render([buildWorkerRole(overrides)]);
}

function text(el: Element | null | undefined): string {
  return el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
}

function tags(el: HTMLElement): string[] {
  return Array.from(el.querySelectorAll('.role-list__tag')).map((t) => text(t));
}

describe('RoleListComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  function renderWithLanguages(role: WorkerRoleCard, rules: number, skills: number): HTMLElement {
    TestBed.configureTestingModule({ imports: [RoleListComponent], providers: [provideRouter([])] });
    const fixture = TestBed.createComponent(RoleListComponent);
    fixture.componentRef.setInput('roles', [role]);
    fixture.componentRef.setInput(
      'languageRules',
      Array.from({ length: rules }, () => buildLanguageRule()),
    );
    fixture.componentRef.setInput(
      'languageSkills',
      Array.from({ length: skills }, () => buildLanguageSkill()),
    );
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it('should tag the language rules and skills of a role that carries them', () => {
    const el = renderWithLanguages(buildWorkerRole({ carriesLanguageRules: true }), 2, 1);

    expect(tags(el)).toContain('2 language rules');
    expect(tags(el)).toContain('1 language skill');
  });

  it('should not tag language rules on a role that does not carry them', () => {
    const el = renderWithLanguages(buildWorkerRole({ carriesLanguageRules: false }), 2, 1);

    expect(tags(el).filter((t) => t.includes('language'))).toEqual([]);
  });

  it('should not tag a language count of zero', () => {
    const el = renderWithLanguages(buildWorkerRole({ carriesLanguageRules: true }), 1, 0);

    expect(tags(el).filter((t) => t.includes('language'))).toEqual(['1 language rule']);
  });

  it('should render one list with one row per role', () => {
    const el = render([buildWorkerRole(), buildWorkerRole({ name: 'review' })]);

    expect(el.querySelectorAll('ul.role-list__list')).toHaveLength(1);
    expect(Array.from(el.querySelectorAll('.role-list__row h3')).map((h) => text(h))).toEqual([
      'implement',
      'review',
    ]);
  });

  it('should make the role name the one link to its details page', () => {
    const el = renderOne({ name: 'triage' });

    const links = el.querySelectorAll('a');
    expect(links).toHaveLength(1);
    expect(links[0].getAttribute('href')).toBe('/settings/roles/triage');
    expect(text(links[0])).toBe('triage');
  });

  it('should hide the chevron from assistive technology', () => {
    const el = renderOne();

    expect(el.querySelector('.role-list__chevron')?.getAttribute('aria-hidden')).toBe('true');
  });

  it('should render the capability pill on the title line and in the side column', () => {
    const el = renderOne({ capability: 'restricted' });

    expect(text(el.querySelector('.role-list__title-line .role-list__status--inline'))).toContain('Restricted');
    expect(text(el.querySelector('.role-list__side .role-list__status--side'))).toContain('Restricted');
  });

  it('should show the purpose', () => {
    expect(text(renderOne().querySelector('.role-list__purpose'))).toBe(
      'Implements the issue and opens a pull request.',
    );
  });

  it('should omit the purpose when the role has none', () => {
    expect(renderOne({ purpose: null }).querySelector('.role-list__purpose')).toBeNull();
  });

  it('should read "Model Default" when the role has no saved model', () => {
    expect(text(renderOne({ model: '' }).querySelector('.role-list__model'))).toBe('Model Default');
  });

  it('should show the saved model as it is', () => {
    expect(text(renderOne({ model: 'claude-opus-4-1-20250805' }).querySelector('.role-list__model'))).toBe(
      'Model claude-opus-4-1-20250805',
    );
  });

  it('should show a Routine and Demanding model with efforts for a role with demand settings', () => {
    const el = render([buildImplementRole({ model: 'sonnet', effort: 'high' }, { model: 'opus', effort: 'xhigh' })]);

    expect(text(el.querySelector('.role-list__model'))).toBe('Routine sonnet (high) · Demanding opus (xhigh)');
  });

  it('should show Default for an empty demand model and drop an empty effort', () => {
    const el = render([buildImplementRole({ model: '', effort: 'low' }, { model: 'sonnet', effort: '' })]);

    expect(text(el.querySelector('.role-list__model'))).toBe('Routine Default (low) · Demanding sonnet');
  });

  it('should count only the role own skills and agents, singular for one', () => {
    const role = buildWorkerRole();

    const el = renderOne({ skills: [...role.skills, ...role.skills], agents: role.agents.slice(0, 1) });

    expect(tags(el).filter((t) => t !== 'No verdict')).toEqual(['2 skills', '1 agent']);
  });

  it('should show "No verdict" when the role has no verdict schema', () => {
    expect(tags(renderOne({ verdictSchema: null, skills: [], agents: [] }))).toEqual(['No verdict']);
  });

  it('should show no tag for a role with a verdict and no skills or agents', () => {
    expect(tags(renderOne({ verdictSchema: '{"type":"object"}', skills: [], agents: [] }))).toEqual([]);
  });

  it('should show the unknown capability pill for an unrecognised capability', () => {
    expect(text(renderOne({ capability: 'sandboxed' }).querySelector('.role-capability'))).toContain(
      'Unknown capability',
    );
  });
});
