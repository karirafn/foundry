using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Domain.Vetting;
using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Improvement.Domain.Entities;

/// <summary>
/// One text of a suggestion. Round 0 is the text intake raised; each vetting rework adds the next round with the vetter's
/// reason and run. Every version is kept.
/// </summary>
internal sealed class SuggestionVersion
{
    // Private parameterless constructor for EF Core materialization.
    private SuggestionVersion()
    {
    }

    public Guid Id { get; private set; }

    public int Round { get; private set; }

    public SuggestionText Title { get; private set; } = null!;

    public SuggestionText Summary { get; private set; } = null!;

    public SuggestionText Change { get; private set; } = null!;

    public IReadOnlyList<SuggestionText> AcceptanceCriteria { get; private set; } = [];

    public MonitoredRepositoryId? TargetRepositoryId { get; private set; }

    /// <summary>Why the vetter reworked the previous version; <see langword="null"/> on round 0.</summary>
    public string? VetterReason { get; private set; }

    /// <summary>The vetting run whose rework wrote this version; <see langword="null"/> on round 0.</summary>
    public Guid? VettingRunId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    internal static SuggestionVersion Intake(
        SuggestionText title,
        SuggestionText summary,
        SuggestionText change,
        IReadOnlyList<SuggestionText> acceptanceCriteria,
        MonitoredRepositoryId? targetRepositoryId,
        DateTimeOffset createdAt) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            Round = 0,
            Title = title,
            Summary = summary,
            Change = change,
            AcceptanceCriteria = acceptanceCriteria,
            TargetRepositoryId = targetRepositoryId,
            CreatedAt = createdAt,
        };

    internal static SuggestionVersion Reworked(
        int round,
        SuggestionRework rework,
        MonitoredRepositoryId? targetRepositoryId,
        string vetterReason,
        Guid vettingRunId,
        DateTimeOffset createdAt) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            Round = round,
            Title = rework.Title,
            Summary = rework.Summary,
            Change = rework.Change,
            AcceptanceCriteria = rework.AcceptanceCriteria,
            TargetRepositoryId = targetRepositoryId,
            VetterReason = vetterReason,
            VettingRunId = vettingRunId,
            CreatedAt = createdAt,
        };
}
