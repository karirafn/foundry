using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>
/// A suggestion's issue exists on the provider. <paramref name="TriggerLabelApplied"/> is read back from the provider:
/// false when it dropped the trigger label, so Foundry will not pick the issue up until a person adds it.
/// </summary>
public sealed record SuggestionIssueFiled(
    Guid SuggestionId,
    int IssueNumber,
    string IssueUrl,
    bool TriggerLabelApplied) : IIntegrationEvent;
