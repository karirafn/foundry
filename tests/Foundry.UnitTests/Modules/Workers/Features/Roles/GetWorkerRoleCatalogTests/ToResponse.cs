using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Roles.GetWorkerRoleCatalogTests;

public sealed class ToResponse
{
    [Fact]
    public void CarriesTheLanguageEntriesAndEachRolesFlag()
    {
        // Arrange
        WorkerRoleCatalog stub = StubWorkerRoleCatalogStore.Catalog();
        LanguageRuleEntry rule = new("r", "csharp", "cs", 11, "r since 2026-11", "languages/csharp/rules/r.md", "Rule.");
        LanguageSkillEntry skill = new("s", "csharp", "Skill.", "languages/csharp/skills/s/SKILL.md", "Skill text.");
        WorkerRoleCatalog catalog = stub with { Content = stub.Content with { LanguageRules = [rule], LanguageSkills = [skill] } };

        // Act
        WorkerRoleCatalogResponse response = GetWorkerRoleCatalog.ToResponse(
            catalog,
            timeoutMinutes: 60,
            new Dictionary<WorkerRole, string>(),
            new Dictionary<ImplementDemand, ImplementTierSettings>());

        // Assert
        response.ShouldSatisfyAllConditions(
            () => response.LanguageRules.ShouldBe([rule]),
            () => response.LanguageSkills.ShouldBe([skill]),
            () => response.Roles.Single(card => card.Name == WorkerRole.Implement.Name).CarriesLanguageRules
                .ShouldBe(WorkerRole.Implement.CarriesLanguageRules));
    }
}
