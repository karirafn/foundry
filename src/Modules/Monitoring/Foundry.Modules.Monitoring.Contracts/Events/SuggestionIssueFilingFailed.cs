using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>The provider refused to file a suggestion's issue for a reason a retry would not change.</summary>
public sealed record SuggestionIssueFilingFailed(Guid SuggestionId, string Reason) : IIntegrationEvent;
