using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Features.Filing;

/// <summary>
/// Resolves the repository a suggestion's issue is filed to: the target repository, or the Foundry repository setting
/// for a Foundry target. Refuses, with the reason, a repository that is unset, removed or not eligible; a removed
/// repository re-added keeps its id (ADR 0117), so filing works again without a change here.
/// </summary>
internal sealed class FilingTargetResolver(
    IGlobalSettingsQueries settingsQueries,
    IRepositoryRemovalQueries removalQueries,
    IRepositoryEligibilityQuery eligibilityQuery)
{
    public const string FoundryRepositoryUnsetReason = "No Foundry repository is set";
    public const string FoundryRepositoryRemovedReason = "The Foundry repository is no longer monitored";
    public const string RepositoryRemovedReason = "The target repository is no longer monitored";

    public async Task<Result<MonitoredRepositoryId>> ResolveAsync(SuggestionTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);

        MonitoredRepositoryId repositoryId;

        if (target.RepositoryId is { } targetRepositoryId)
        {
            repositoryId = targetRepositoryId;
        }
        else
        {
            FoundryRepositorySetting setting = await settingsQueries.GetFoundryRepositoryIdAsync(cancellationToken);

            switch (setting)
            {
                case FoundryRepositorySetting.Monitored monitored:
                    repositoryId = MonitoredRepositoryId.From(monitored.RepositoryId);
                    break;
                case FoundryRepositorySetting.RepositoryRemoved:
                    return Refused(FoundryRepositoryRemovedReason);
                default:
                    return Refused(FoundryRepositoryUnsetReason);
            }
        }

        if (await removalQueries.IsRemovedAsync(repositoryId, cancellationToken))
        {
            return Refused(RepositoryRemovedReason);
        }

        IReadOnlyList<EligibleRepository> eligible =
            await eligibilityQuery.GetEligibleRepositoriesAsync([repositoryId.Value], cancellationToken);

        if (eligible.Count == 0)
        {
            IReadOnlyDictionary<Guid, string> statuses =
                await eligibilityQuery.GetEligibilityStatusesAsync([repositoryId.Value], cancellationToken);
            string status = statuses.TryGetValue(repositoryId.Value, out string? known) ? known : "unknown";
            return Refused($"The target repository is not eligible (eligibility: {status})");
        }

        return repositoryId;
    }

    private static Result<MonitoredRepositoryId> Refused(string reason) =>
        Result<MonitoredRepositoryId>.Fail(SuggestionFilingErrors.TargetRefused(reason));
}
