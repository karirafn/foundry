using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Workers.Features.Roles;

/// <summary>The worker image the role catalog belongs to.</summary>
/// <param name="Tag">The worker image tag.</param>
/// <param name="ImageId">The image ID, when known.</param>
/// <param name="BuiltAt">When the image was built (or, with image build disabled, created).</param>
/// <param name="Commit">The Foundry commit the API and the image build context come from, when known.</param>
/// <param name="Verified">
/// Whether the catalog was captured from the image's own build context. <see langword="false"/> when image build is
/// disabled: the catalog was read from disk and may differ from the operator-supplied image.
/// </param>
internal sealed record WorkerRoleImage(string Tag, string? ImageId, DateTimeOffset BuiltAt, string? Commit, bool Verified);

/// <summary>A read-only role card: everything a role contributes to a run.</summary>
/// <param name="Name">The role name, as recorded on worker runs.</param>
/// <param name="Purpose">The role plugin's description.</param>
/// <param name="Capability">The capability profile the role runs under: <c>restricted</c> or <c>full</c> (ADR 0098).</param>
/// <param name="SystemPrompt">The role's system prompt template, placeholders unfilled.</param>
/// <param name="TaskPrompt">The role's task prompt template, placeholders unfilled.</param>
/// <param name="Skills">The role plugin's skills.</param>
/// <param name="Agents">The role plugin's agents.</param>
/// <param name="VerdictSchema">The JSON schema of the role's verdict; <see langword="null"/> when the role has none.</param>
/// <param name="Model">
/// The role's model setting: a Claude Code alias or a model ID; empty for the CLI's account default, and always empty
/// for the implement role, whose model is set per demand (ADR 0095).
/// </param>
/// <param name="DemandModels">
/// The implement role's Tier Models, routine first, then demanding; empty for every other role.
/// </param>
/// <param name="PrincipleSections">The Principle Sections the role's system prompt carries, in the fixed order.</param>
/// <param name="Principles">
/// The role's assembled Worker Principles: the framing followed by its sections; empty when it selects none.
/// </param>
/// <param name="DecisionRule">The ask-or-decide rule the role's system prompt carries; empty when it carries none.</param>
/// <param name="CarriesLanguageRules">Whether runs of the role get the Language Rules and Language Skills.</param>
internal sealed record WorkerRoleCard(
    string Name,
    string? Purpose,
    string Capability,
    string SystemPrompt,
    string TaskPrompt,
    IReadOnlyList<RolePluginComponent> Skills,
    IReadOnlyList<RolePluginComponent> Agents,
    string? VerdictSchema,
    string Model,
    IReadOnlyList<ImplementDemandModel> DemandModels,
    IReadOnlyList<string> PrincipleSections,
    string Principles,
    string DecisionRule,
    bool CarriesLanguageRules);

/// <summary>The plugin loaded for every role.</summary>
internal sealed record SharedRolePlugin(
    string? Description,
    IReadOnlyList<RolePluginComponent> Skills,
    IReadOnlyList<RolePluginComponent> Agents);

/// <summary>The role catalog of the running worker image, with the system-prompt sections Foundry adds.</summary>
/// <param name="Image">The image the catalog belongs to.</param>
/// <param name="Roles">One card per role.</param>
/// <param name="Shared">The plugin loaded for every role.</param>
/// <param name="PromptSections">The system-prompt sections Foundry adds, in assembly order.</param>
/// <param name="RolePromptSlot">The marker standing for the role's system prompt in <paramref name="PromptSections"/>.</param>
/// <param name="PrinciplesSlot">The marker standing for the role's Worker Principles in <paramref name="PromptSections"/>.</param>
/// <param name="DecisionsSlot">The marker standing for the role's ask-or-decide rule in <paramref name="PromptSections"/>.</param>
/// <param name="PrincipleSections">Every Principle Section name, in the fixed order.</param>
/// <param name="LanguageRules">The Language Rules under <c>workers/languages/</c>.</param>
/// <param name="LanguageSkills">The Language Skills under <c>workers/languages/</c>.</param>
internal sealed record WorkerRoleCatalogResponse(
    WorkerRoleImage Image,
    IReadOnlyList<WorkerRoleCard> Roles,
    SharedRolePlugin Shared,
    IReadOnlyList<PromptSectionDescriptor> PromptSections,
    string RolePromptSlot,
    string PrinciplesSlot,
    string DecisionsSlot,
    IReadOnlyList<string> PrincipleSections,
    IReadOnlyList<LanguageRuleEntry> LanguageRules,
    IReadOnlyList<LanguageSkillEntry> LanguageSkills);

internal static class GetWorkerRoleCatalog
{
    internal static readonly Error NotLoaded = new(
        "Worker.RoleCatalogNotLoaded",
        "The worker role catalog is not loaded yet. It is read during the worker image build; wait for the build to finish.");

    private static readonly ImplementDemand[] TierOrder = [ImplementDemand.Routine, ImplementDemand.Demanding];

    internal static WorkerRoleCatalogResponse ToResponse(
        WorkerRoleCatalog catalog,
        int timeoutMinutes,
        IReadOnlyDictionary<WorkerRole, string> models,
        IReadOnlyDictionary<ImplementDemand, ImplementTierSettings> tiers)
    {
        WorkerImageProvenance image = catalog.Image;
        ImplementDemandModel[] demandModels =
        [
            .. TierOrder.Select(demand => tiers.TryGetValue(demand, out ImplementTierSettings? tier)
                ? new ImplementDemandModel(demand, tier.Model, tier.Effort)
                : new ImplementDemandModel(demand, string.Empty, string.Empty)),
        ];

        return new WorkerRoleCatalogResponse(
            new WorkerRoleImage(image.Tag, image.ImageId, image.LoadedAt, image.Commit, image.Verified),
            [
                .. catalog.Content.Roles.Select(role => new WorkerRoleCard(
                    role.Role.Name,
                    role.Plugin.Description,
                    role.Capability.ToName(),
                    role.SystemPromptTemplate,
                    role.TaskPromptTemplate,
                    role.Plugin.Skills,
                    role.Plugin.Agents,
                    role.VerdictSchema,
                    role.Role == WorkerRole.Implement ? string.Empty : models.GetValueOrDefault(role.Role, string.Empty),
                    role.Role == WorkerRole.Implement ? demandModels : [],
                    [.. role.Role.PrincipleSections.InOrder.Select(section => section.ToName())],
                    catalog.Content.PrinciplesFor(role.Role),
                    catalog.Content.DecisionRuleFor(role.Role),
                    role.Role.CarriesLanguageRules)),
            ],
            new SharedRolePlugin(
                catalog.Content.Shared.Description,
                catalog.Content.Shared.Skills,
                catalog.Content.Shared.Agents),
            SystemPromptBuilder.DescribeSections(timeoutMinutes),
            SystemPromptBuilder.RolePromptSlot,
            SystemPromptBuilder.PrinciplesSlot,
            SystemPromptBuilder.DecisionsSlot,
            [.. PrincipleSectionNames.All.Select(section => section.ToName())],
            catalog.Content.LanguageRules,
            catalog.Content.LanguageSkills);
    }

    internal static class Endpoint
    {
        public static void Map(RouteGroupBuilder group)
        {
            group.MapGet("/", static async (
                    IWorkerRoleCatalogStore store,
                    IGlobalSettingsQueries settingsQueries,
                    DbContext dbContext,
                    CancellationToken cancellationToken) =>
                {
                    WorkerRoleCatalog? catalog = store.Current;

                    if (catalog is null)
                    {
                        return (Results<Ok<WorkerRoleCatalogResponse>, ProblemHttpResult>)NotLoaded.ToProblem(
                            StatusCodes.Status503ServiceUnavailable);
                    }

                    int timeoutMinutes = await settingsQueries.GetTimeoutMinutesAsync(cancellationToken);

                    Dictionary<WorkerRole, string> models = await dbContext.Set<WorkerRoleSettings>()
                        .AsNoTracking()
                        .ToDictionaryAsync(settings => settings.Role, settings => settings.Model, cancellationToken);

                    Dictionary<ImplementDemand, ImplementTierSettings> tiers = await dbContext.Set<ImplementTierSettings>()
                        .AsNoTracking()
                        .ToDictionaryAsync(tier => tier.Demand, cancellationToken);

                    return TypedResults.Ok(ToResponse(catalog, timeoutMinutes, models, tiers));
                })
                .WithName("GetWorkerRoleCatalog")
                .WithSummary("Returns the worker roles of the running worker image, read-only, with the system-prompt sections Foundry adds")
                .Produces<WorkerRoleCatalogResponse>()
                .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        }
    }
}

internal static class WorkerRoleEndpoints
{
    internal static IEndpointRouteBuilder MapWorkerRoleEndpoints(this IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup("/api/worker-roles")
            .WithTags("Worker Roles");

        GetWorkerRoleCatalog.Endpoint.Map(group);
        GetWorkerRoleModels.Endpoint.Map(group);
        UpdateWorkerRoleModel.Endpoint.Map(group);
        UpdateImplementDemandModel.Endpoint.Map(group);

        return routes;
    }
}
