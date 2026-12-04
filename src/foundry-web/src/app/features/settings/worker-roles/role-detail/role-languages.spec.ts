import { TestBed } from '@angular/core/testing';
import { RoleLanguagesComponent } from './role-languages';
import { buildLanguageRule, buildLanguageSkill } from '../../testing/worker-role-catalog.fixture';
import { LanguageRule, LanguageSkill } from '../worker-role.service';

function render(rules: readonly LanguageRule[], skills: readonly LanguageSkill[]): HTMLElement {
  TestBed.configureTestingModule({ imports: [RoleLanguagesComponent] });
  const fixture = TestBed.createComponent(RoleLanguagesComponent);
  fixture.componentRef.setInput('rules', rules);
  fixture.componentRef.setInput('skills', skills);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function text(el: Element | null | undefined): string {
  return el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
}

describe('RoleLanguagesComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('should show a rule by name, predicates, knowledge-gap marker and text', () => {
    const el = render([buildLanguageRule()], []);

    const summary = text(el.querySelector('.role-languages__rules summary'));
    expect(summary).toContain('csharp-unions');
    expect(summary).toContain('extension: cs');
    expect(summary).toContain('min-tfm: 11');
    expect(summary).toContain('knowledge gap: csharp-unions since 2026-11');
    expect(el.querySelector('.role-languages__rules pre')!.textContent).toContain(
      'Load the `csharp-unions` skill.',
    );
  });

  it('should omit predicates a rule does not declare', () => {
    const el = render(
      [buildLanguageRule({ extension: null, minTfm: null, knowledgeGap: null })],
      [],
    );

    const summary = text(el.querySelector('.role-languages__rules summary'));
    expect(summary).not.toContain('extension');
    expect(summary).not.toContain('min-tfm');
    expect(summary).not.toContain('knowledge gap');
  });

  it('should show a skill by name, description and text', () => {
    const el = render([], [buildLanguageSkill()]);

    expect(text(el.querySelector('.role-languages__skills summary'))).toContain(
      'C# 15 union syntax.',
    );
    expect(el.querySelector('.role-languages__skills pre')!.textContent).toContain('union Pet');
    expect(el.querySelector('.role-languages__rules')).toBeNull();
  });

  it('should say so when the image holds no rules or skills', () => {
    const el = render([], []);

    expect(text(el)).toContain('holds no language rules or skills');
  });
});
