using Foundry.Shared;

namespace Foundry.Modules.Improvement.Contracts.Events;

/// <summary>
/// A suggestion in <c>vetting</c> needs a vetting run. <paramref name="VettingId"/> is new for every request; the run's
/// verdict or failure carries it back, and only the suggestion's current request is acted on. <paramref name="Round"/> is
/// the round of the version to vet: 0 for the intake text, one more for each rework.
/// </summary>
public sealed record SuggestionVettingRequested(Guid SuggestionId, Guid VettingId, int Round) : IIntegrationEvent;

/// <summary>
/// A vetting run returned a schema-valid verdict. <paramref name="Verdict"/> is <see cref="SuggestionVettingVerdicts.Holds"/>,
/// <see cref="SuggestionVettingVerdicts.Rework"/> or <see cref="SuggestionVettingVerdicts.Dismiss"/>;
/// <paramref name="Reworked"/> is set for a rework only.
/// </summary>
public sealed record SuggestionVettingCompleted(
    Guid SuggestionId,
    Guid VettingId,
    Guid WorkerRunId,
    string Verdict,
    string Reason,
    SuggestionVettingRework? Reworked,
    DateTimeOffset CompletedAt) : IIntegrationEvent;

/// <summary>
/// The rewritten suggestion a rework returns. <paramref name="Target"/> is <see cref="SuggestionVettingTargets.Foundry"/>
/// or <see cref="SuggestionVettingTargets.Repository"/>; <paramref name="Evidence"/> names the cited entry ids the rework
/// keeps, and may be empty.
/// </summary>
public sealed record SuggestionVettingRework(
    string Title,
    string Summary,
    string Change,
    IReadOnlyList<string> AcceptanceCriteria,
    string Target,
    IReadOnlyList<string> Evidence);

/// <summary>
/// A vetting run failed. <paramref name="Category"/> is the failure's category token; <paramref name="IsHold"/> is
/// <see langword="true"/> when the failure came from a hold (a paused host, a usage limit, Docker unavailable) rather than
/// the run itself.
/// </summary>
public sealed record SuggestionVettingFailed(
    Guid SuggestionId,
    Guid VettingId,
    Guid WorkerRunId,
    string Category,
    string Reason,
    bool IsHold,
    DateTimeOffset FailedAt) : IIntegrationEvent;

/// <summary>The verdict tokens of <see cref="SuggestionVettingCompleted.Verdict"/>.</summary>
public static class SuggestionVettingVerdicts
{
    public const string Holds = "holds";

    public const string Rework = "rework";

    public const string Dismiss = "dismiss";
}

/// <summary>The target tokens of <see cref="SuggestionVettingRework.Target"/>.</summary>
public static class SuggestionVettingTargets
{
    public const string Foundry = "foundry";

    public const string Repository = "repository";
}
