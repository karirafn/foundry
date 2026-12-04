import { ChangeDetectionStrategy, Component, InputSignal, Signal, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { RoleCapabilityComponent } from '../role-shared/role-capability';
import { ImplementDemand, LanguageRule, LanguageSkill, WorkerRoleCard } from '../worker-role.service';

const DEMAND_TERMS: readonly { readonly demand: ImplementDemand; readonly term: string }[] = [
  { demand: 'routine', term: 'Routine' },
  { demand: 'demanding', term: 'Demanding' },
];

interface RoleRow {
  readonly role: WorkerRoleCard;
  readonly modelLine: string;
  readonly tags: readonly string[];
}

function count(n: number, noun: string): string {
  return `${n} ${noun}${n === 1 ? '' : 's'}`;
}

function modelLine(role: WorkerRoleCard): string {
  const demands: string[] = DEMAND_TERMS.flatMap(({ demand, term }) => {
    const setting = role.demandModels.find((d) => d.demand === demand);
    if (setting === undefined) {
      return [];
    }
    const model = setting.model || 'Default';
    return [setting.effort ? `${term} ${model} (${setting.effort})` : `${term} ${model}`];
  });
  return demands.length > 0 ? demands.join(' · ') : `Model ${role.model || 'Default'}`;
}

function tags(role: WorkerRoleCard, languageRules: number, languageSkills: number): string[] {
  const carries: boolean = role.carriesLanguageRules;
  return [
    ...(role.skills.length > 0 ? [count(role.skills.length, 'skill')] : []),
    ...(role.agents.length > 0 ? [count(role.agents.length, 'agent')] : []),
    ...(carries && languageRules > 0 ? [count(languageRules, 'language rule')] : []),
    ...(carries && languageSkills > 0 ? [count(languageSkills, 'language skill')] : []),
    ...(role.verdictSchema === null ? ['No verdict'] : []),
  ];
}

/** The worker roles as one list; each row is a single link to the role's details page. */
@Component({
  selector: 'fd-role-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, RoleCapabilityComponent],
  template: `
    <ul class="role-list__list" role="list">
      @for (row of _rows(); track row.role.name) {
        <li class="role-list__row">
          <div class="role-list__main">
            <div class="role-list__title-line">
              <h3 class="role-list__title">
                <a class="role-list__name" [routerLink]="['/settings/roles', row.role.name]">{{
                  row.role.name
                }}</a>
              </h3>
              <fd-role-capability
                class="role-list__status--inline"
                [capability]="row.role.capability"
              />
            </div>
            @if (row.role.purpose) {
              <p class="role-list__purpose">{{ row.role.purpose }}</p>
            }
            <p class="role-list__meta">
              <span class="role-list__model">{{ row.modelLine }}</span>
              @for (tag of row.tags; track tag) {
                <span class="role-list__tag">{{ tag }}</span>
              }
            </p>
          </div>
          <div class="role-list__side">
            <fd-role-capability class="role-list__status--side" [capability]="row.role.capability" />
            <svg
              class="role-list__chevron"
              xmlns="http://www.w3.org/2000/svg"
              width="16"
              height="16"
              viewBox="0 0 24 24"
              fill="none"
              stroke="currentColor"
              stroke-width="2"
              stroke-linecap="round"
              stroke-linejoin="round"
              aria-hidden="true"
              focusable="false"
            >
              <path d="m9 6 6 6-6 6" />
            </svg>
          </div>
        </li>
      }
    </ul>
  `,
  styleUrl: './role-list.scss',
})
export class RoleListComponent {
  readonly roles: InputSignal<readonly WorkerRoleCard[]> = input.required<readonly WorkerRoleCard[]>();

  readonly languageRules: InputSignal<readonly LanguageRule[]> = input<readonly LanguageRule[]>([]);
  readonly languageSkills: InputSignal<readonly LanguageSkill[]> = input<readonly LanguageSkill[]>(
    [],
  );

  protected readonly _rows: Signal<readonly RoleRow[]> = computed(() =>
    this.roles().map((role) => ({
      role,
      modelLine: modelLine(role),
      tags: tags(role, this.languageRules().length, this.languageSkills().length),
    })),
  );
}
