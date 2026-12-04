using Foundry.Shared;

namespace Foundry.Modules.Improvement.Contracts.Events;

/// <summary>
/// The postmortem record of <paramref name="IssueId"/>'s terminal entry finished at <paramref name="FinishedAt"/> moved to
/// <paramref name="Status"/>, one of <see cref="Queries.PostmortemStatusTokens"/>.
/// </summary>
public sealed record PostmortemStatusChanged(Guid IssueId, string Status, DateTimeOffset FinishedAt) : IIntegrationEvent;
