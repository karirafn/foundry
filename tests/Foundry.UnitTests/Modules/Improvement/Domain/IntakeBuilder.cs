using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Shouldly;

namespace Foundry.UnitTests.Modules.Improvement.Domain;

/// <summary>Builds verdicts and metric entries for intake tests, and raises suggestions through intake itself.</summary>
internal static class IntakeBuilder
{
    public static readonly DateTimeOffset RaisedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>The role run whose verdict intake takes in, unless a test names another.</summary>
    public static readonly Guid RoleRunId = Guid.Parse("0196f0a2-0000-7000-8000-000000000001");

    public static MetricEntry Entry(string id, Guid[]? runIds = null, MonitoredRepositoryId? repositoryId = null, decimal? value = 3m, decimal? denominator = 10m)
    {
        MetricEntryId entryId = MetricEntryId.Create(id).ShouldBeOfType<Result<MetricEntryId>.Success>().Value;
        return MetricEntry.Create(entryId, $"definition of {id}", value, denominator, runIds ?? [], repositoryId)
            .ShouldBeOfType<Result<MetricEntry>.Success>().Value;
    }

    public static SuggestionProposal Proposal(
        int benefit = 4,
        string[]? entryIds = null,
        MonitoredRepositoryId? target = null,
        string title = "Name the test command in the issue template") =>
        new(
            target,
            title,
            "Runs guess the test command.",
            "Add a test command field.",
            ["The template has a test command field."],
            "feature",
            benefit,
            "S",
            "medium",
            entryIds ?? ["e1"]);

    public static ImprovementVerdict Proposing(params SuggestionProposal[] proposals) => new(proposals, [], []);

    public static ImprovementVerdict Citing(params SuggestionCitation[] citations) => new([], citations, []);

    public static ImprovementVerdict Withdrawing(params SuggestionWithdrawalRequest[] withdrawals) => new([], [], withdrawals);

    public static IntakeResult TakeIn(
        ImprovementRole role,
        ImprovementVerdict verdict,
        IReadOnlyList<MetricEntry> entries,
        IReadOnlyCollection<Suggestion>? stored = null,
        IReadOnlyDictionary<Guid, DateTimeOffset>? runEndTimes = null,
        DateTimeOffset? at = null,
        Guid? workerRunId = null)
    {
        IReadOnlyCollection<Suggestion> storedSuggestions = stored ?? [];
        return SuggestionIntake.TakeIn(
            verdict,
            new IntakeContext(
                role,
                workerRunId ?? RoleRunId,
                entries,
                storedSuggestions.Select(s => s.Id).ToHashSet(),
                storedSuggestions,
                runEndTimes ?? new Dictionary<Guid, DateTimeOffset>(),
                at ?? RaisedAt));
    }

    /// <summary>Raises one suggestion through a postmortem verdict citing <paramref name="entry"/>.</summary>
    public static Suggestion Raise(MetricEntry entry, int benefit = 4, DateTimeOffset? at = null, MonitoredRepositoryId? target = null)
    {
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            Proposing(Proposal(benefit, [entry.Id.Value], target)),
            [entry],
            at: at ?? RaisedAt);
        return result.Raised.ShouldHaveSingleItem();
    }

    public static SuggestionText Text(string value) =>
        SuggestionText.Create(value).ShouldBeOfType<Result<SuggestionText>.Success>().Value;
}
