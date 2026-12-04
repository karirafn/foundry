import { ChangeDetectionStrategy, Component, InputSignal, input } from '@angular/core';
import { PromptTextComponent } from '../prompt-text';
import { LanguageRule, LanguageSkill } from '../worker-role.service';

/** The Language Rules and Language Skills the workers of a role carry, read from `workers/languages/`. */
@Component({
  selector: 'fd-role-languages',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [PromptTextComponent],
  template: `
    <section class="role-languages" aria-labelledby="role-languages-title">
      <h3 class="role-languages__title" id="role-languages-title">Language rules and skills</h3>
      @if (rules().length === 0 && skills().length === 0) {
        <p class="role-languages__hint">The worker image holds no language rules or skills.</p>
      }
      @if (rules().length > 0) {
        <h4 class="role-languages__sub-title">Rules</h4>
        <ul class="role-languages__list role-languages__rules" role="list">
          @for (rule of rules(); track rule.path) {
            <li>
              <details class="role-languages__entry">
                <summary>
                  <code class="role-languages__name">{{ rule.name }}</code>
                  <span class="role-languages__badge">{{ rule.language }}</span>
                  @if (rule.extension) {
                    <span class="role-languages__badge">extension: {{ rule.extension }}</span>
                  }
                  @if (rule.minTfm !== null) {
                    <span class="role-languages__badge">min-tfm: {{ rule.minTfm }}</span>
                  }
                  @if (rule.knowledgeGap) {
                    <span class="role-languages__badge role-languages__gap"
                      >knowledge gap: {{ rule.knowledgeGap }}</span
                    >
                  }
                </summary>
                <p class="role-languages__hint role-languages__path">
                  <code>{{ rule.path }}</code>
                </p>
                <fd-prompt-text [text]="rule.content" [regionLabel]="rule.name + ' rule'" />
              </details>
            </li>
          }
        </ul>
      }
      @if (skills().length > 0) {
        <h4 class="role-languages__sub-title">Skills</h4>
        <ul class="role-languages__list role-languages__skills" role="list">
          @for (skill of skills(); track skill.path) {
            <li>
              <details class="role-languages__entry">
                <summary>
                  <code class="role-languages__name">{{ skill.name }}</code>
                  <span class="role-languages__badge">{{ skill.language }}</span>
                  <span class="role-languages__description">{{ skill.description }}</span>
                </summary>
                <p class="role-languages__hint role-languages__path">
                  <code>{{ skill.path }}</code>
                </p>
                <fd-prompt-text [text]="skill.content" [regionLabel]="skill.name + ' skill'" />
              </details>
            </li>
          }
        </ul>
      }
    </section>
  `,
  styleUrl: './role-languages.scss',
})
export class RoleLanguagesComponent {
  readonly rules: InputSignal<readonly LanguageRule[]> = input.required<readonly LanguageRule[]>();
  readonly skills: InputSignal<readonly LanguageSkill[]> =
    input.required<readonly LanguageSkill[]>();
}
