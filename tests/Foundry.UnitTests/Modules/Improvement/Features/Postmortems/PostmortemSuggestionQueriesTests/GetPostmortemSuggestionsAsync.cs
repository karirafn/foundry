using System.Text;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Postmortems.PostmortemSuggestionQueriesTests;

public sealed class GetPostmortemSuggestionsAsync : PostmortemDatabase
{
    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.From(Guid.Parse("0196f0a2-0000-7000-8000-0000000000aa"));

    private static readonly MetricEntry E1 = Entry("e1");

    private static readonly string LongSummary = new('s', 500);

    [Fact]
    public async Task WhenNoSuggestionExists_ReturnsNone()
    {
        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenOneSuggestionIsFiled_ReturnsItWithTitleAndSummary()
    {
        // Arrange
        Suggestion filed = Filed(RaisedAt.AddDays(1));
        await StoreAsync(filed);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.ShouldHaveSingleItem().ShouldBe(new PostmortemSuggestionEntry.Active(
            filed.Id.Value,
            "issue_created",
            filed.Title.Value,
            filed.Summary.Value));
    }

    [Fact]
    public async Task WhenIntakeRaisedASuggestionIntoVetting_ReturnsItAsActiveWithItsState()
    {
        // Arrange
        Suggestion vetting = RaiseInVetting(E1);
        await StoreAsync(vetting);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.ShouldHaveSingleItem().ShouldBe(new PostmortemSuggestionEntry.Active(
            vetting.Id.Value,
            "vetting",
            vetting.Title.Value,
            vetting.Summary.Value));
    }

    [Fact]
    public async Task WhenASuggestionIsDismissed_ReturnsItWithTheDismissalReason()
    {
        // Arrange
        Suggestion dismissed = Dismissed("Not worth it", RaisedAt.AddDays(1));
        await StoreAsync(dismissed);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.ShouldHaveSingleItem().ShouldBe(new PostmortemSuggestionEntry.Closed(
            dismissed.Id.Value,
            "dismissed",
            dismissed.Title.Value,
            "Not worth it"));
    }

    [Fact]
    public async Task WhenASuggestionIsMerged_ReturnsItAsActiveWithTitleAndSummary()
    {
        // Arrange
        Suggestion merged = Merged(RaisedAt.AddDays(2));
        await StoreAsync(merged);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.ShouldHaveSingleItem().ShouldBe(new PostmortemSuggestionEntry.Active(
            merged.Id.Value,
            "merged",
            merged.Title.Value,
            merged.Summary.Value));
    }

    [Fact]
    public async Task WhenASuggestionIsMeasured_LeavesItOut()
    {
        // Arrange
        Suggestion measured = Merged(RaisedAt.AddDays(2));
        measured.MarkMeasured(Measurement.WithoutWindow, RaisedAt.AddDays(3)).ShouldBeTrue();
        await StoreAsync(measured);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenFiledAndMergedExceedTheBudget_DropsTheOldestOfBothFirst()
    {
        // Arrange
        Suggestion[] tier = [.. Enumerable.Range(0, 40).Select(i => i % 2 == 0
            ? Filed(RaisedAt.AddDays(1).AddMinutes(i), LongSummary)
            : Merged(RaisedAt.AddDays(1).AddMinutes(i), LongSummary))];
        await StoreAsync(tier);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        List<Guid> kept = [.. entries.Select(e => e.SuggestionId)];
        kept.ShouldSatisfyAllConditions(
            () => kept.Count.ShouldBeInRange(1, tier.Length - 1),
            () => kept.ShouldBe([.. tier.Reverse().Take(kept.Count).Select(s => s.Id.Value)]));
    }

    [Fact]
    public async Task ReturnsOnlyRelevantSuggestionsForTheRepositoryAndFoundry_AndLeavesOutTheRest()
    {
        // Arrange
        Suggestion foundryOpen = RaiseOpen(E1);
        Suggestion repositoryOpen = RaiseOpen(E1, target: RepositoryId);
        Suggestion otherRepository = RaiseOpen(E1, target: MonitoredRepositoryId.From(Guid.NewGuid()));
        Suggestion closedUnmerged = Filed(RaisedAt.AddDays(1));
        closedUnmerged.CloseUnmerged(RaisedAt.AddDays(2)).ShouldBeTrue();
        Suggestion stale = RaiseOpen(E1);
        for (int verdict = 0; verdict < ImprovementThresholds.RetrospectivesUntilStale; verdict++)
        {
            stale.CountUncitedRetrospective(RaisedAt.AddDays(1), RoleRunId);
        }

        Suggestion measured = Merged(RaisedAt.AddDays(2));
        measured.MarkMeasured(Measurement.WithoutWindow, RaisedAt.AddDays(3)).ShouldBeTrue();
        await StoreAsync(foundryOpen, repositoryOpen, otherRepository, closedUnmerged, stale, measured);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.Select(e => e.SuggestionId).ShouldBe(
            [foundryOpen.Id.Value, repositoryOpen.Id.Value, closedUnmerged.Id.Value],
            ignoreOrder: true);
    }

    [Fact]
    public async Task WhenFiledOpenAndClosedExceedTheBudget_DropsClosedOldestFirst()
    {
        // Arrange
        Suggestion[] filed = [.. Enumerable.Range(0, 5).Select(i => Filed(RaisedAt.AddDays(1).AddMinutes(i), LongSummary))];
        Suggestion[] open = [.. Enumerable.Range(0, 5).Select(_ => RaiseWith(LongSummary))];
        Suggestion[] closed = [.. Enumerable.Range(0, 40).Select(i => Dismissed(new string('r', 400), RaisedAt.AddDays(1).AddMinutes(i)))];
        await StoreAsync([.. filed, .. open, .. closed]);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        List<Guid> keptClosed = [.. entries.OfType<PostmortemSuggestionEntry.Closed>().Select(e => e.SuggestionId)];
        entries.ShouldSatisfyAllConditions(
            () => entries.Count(e => e.State == "issue_created").ShouldBe(filed.Length),
            () => entries.Count(e => e.State == "open").ShouldBe(open.Length),
            () => keptClosed.Count.ShouldBeInRange(1, closed.Length - 1),
            () => keptClosed.ShouldBe([.. closed.Reverse().Take(keptClosed.Count).Select(s => s.Id.Value)]),
            () => entries.Sum(Size).ShouldBeLessThanOrEqualTo(ImprovementThresholds.PostmortemSuggestionsMaxBytes));
    }

    [Fact]
    public async Task WhenOpenSuggestionsExceedTheBudget_DropsTheLowestRankedFirst()
    {
        // Arrange
        Suggestion best = RaiseWith(LongSummary, benefit: 5);
        Suggestion[] lower = [.. Enumerable.Range(0, 40).Select(_ => RaiseWith(LongSummary, benefit: 3))];
        await StoreAsync([best, .. lower]);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.ShouldSatisfyAllConditions(
            () => entries.Count.ShouldBeInRange(1, lower.Length),
            () => entries[0].SuggestionId.ShouldBe(best.Id.Value),
            () => entries.Sum(Size).ShouldBeLessThanOrEqualTo(ImprovementThresholds.PostmortemSuggestionsMaxBytes));
    }

    [Fact]
    public async Task WhenFiledSuggestionsAloneExceedTheBudget_DropsTheOldestFirst()
    {
        // Arrange
        Suggestion[] filed = [.. Enumerable.Range(0, 40).Select(i => Filed(RaisedAt.AddDays(1).AddMinutes(i), LongSummary))];
        await StoreAsync(filed);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        List<Guid> kept = [.. entries.Select(e => e.SuggestionId)];
        kept.ShouldSatisfyAllConditions(
            () => kept.Count.ShouldBeInRange(1, filed.Length - 1),
            () => kept.ShouldBe([.. filed.Reverse().Take(kept.Count).Select(s => s.Id.Value)]),
            () => entries.Sum(Size).ShouldBeLessThanOrEqualTo(ImprovementThresholds.PostmortemSuggestionsMaxBytes));
    }

    [Fact]
    public async Task WhenOneSuggestionAloneExceedsTheBudget_KeepsIt()
    {
        // Arrange
        Suggestion large = Dismissed(new string('x', ImprovementThresholds.PostmortemSuggestionsMaxBytes + 1), RaisedAt.AddDays(1));
        await StoreAsync(large);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries = await QueryAsync();

        // Assert
        entries.ShouldHaveSingleItem().SuggestionId.ShouldBe(large.Id.Value);
    }

    private static int Size(PostmortemSuggestionEntry entry) =>
        Encoding.UTF8.GetByteCount(entry.SuggestionId.ToString())
            + Encoding.UTF8.GetByteCount(entry.Title)
            + Encoding.UTF8.GetByteCount(entry switch
            {
                PostmortemSuggestionEntry.Active active => active.Summary,
                PostmortemSuggestionEntry.Closed closed => closed.Reason,
                _ => string.Empty,
            });

    private static Suggestion RaiseWith(string summary, int benefit = 4)
    {
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            Proposing(Proposal(benefit, [E1.Id.Value]) with { Summary = summary }),
            [E1]);
        Suggestion suggestion = result.Raised.ShouldHaveSingleItem();
        Uphold(suggestion, RaisedAt);
        return suggestion;
    }

    private static Suggestion Filed(DateTimeOffset at, string? summary = null)
    {
        Suggestion suggestion = summary is null ? RaiseOpen(E1) : RaiseWith(summary);
        suggestion.MarkIssueCreated(42, "https://github.com/owner/repo/issues/42", triggerLabelApplied: true, at).ShouldBeTrue();
        return suggestion;
    }

    private static Suggestion Merged(DateTimeOffset at, string? summary = null)
    {
        Suggestion suggestion = Filed(at.AddMinutes(-1), summary);
        suggestion.MarkMerged(at, null).ShouldBeTrue();
        return suggestion;
    }

    private static Suggestion Dismissed(string reason, DateTimeOffset at)
    {
        Suggestion suggestion = RaiseOpen(E1);
        suggestion.Dismiss(Text(reason), at).ShouldBeTrue();
        return suggestion;
    }

    private async Task StoreAsync(params Suggestion[] suggestions)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<Suggestion>().AddRange(suggestions);
        await dbContext.SaveChangesAsync(Ct);
    }

    private async Task<IReadOnlyList<PostmortemSuggestionEntry>> QueryAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await new PostmortemSuggestionQueries(dbContext).GetPostmortemSuggestionsAsync(RepositoryId.Value, Ct);
    }
}
