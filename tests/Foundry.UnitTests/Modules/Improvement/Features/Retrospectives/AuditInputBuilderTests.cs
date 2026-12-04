using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives;

public sealed class AuditInputBuilderTests : RetrospectiveDatabase
{
    private static readonly MetricEntry E1 = Entry("e1");

    private sealed class NoRepositories : IMonitoredRepositoryListQueries
    {
        public Task<IReadOnlyList<MonitoredRepositoryListing>> GetMonitoredRepositoriesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MonitoredRepositoryListing>>([]);

        public Task<IReadOnlyList<MonitoredRepositoryListing>> GetRepositoriesIncludingRemovedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MonitoredRepositoryListing>>([]);
    }

    private async Task<(AuditInput Input, JsonElement Suggestions)> BuildAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        AuditInput input = await new AuditInputBuilder(dbContext, new NoRepositories(), new NullGlobalSettingsQueries()).BuildAsync(Ct);
        return (input, JsonElement.Parse(input.SuggestionsJson));
    }

    private static Suggestion Dismissed(string reason, DateTimeOffset at)
    {
        Suggestion suggestion = Raise(E1);
        suggestion.Dismiss(Text(reason), at).ShouldBeTrue();
        return suggestion;
    }

    [Fact]
    public async Task WhenASuggestionIsFiled_ListsItWithItsIssueNumberAndGivesItsId()
    {
        // Arrange
        Suggestion filed = Raise(E1);
        filed.MarkIssueCreated(42, "https://github.com/owner/repo/issues/42", triggerLabelApplied: true, RaisedAt.AddDays(1)).ShouldBeTrue();
        await StoreAsync(filed);

        // Act
        (AuditInput input, JsonElement document) = await BuildAsync();

        // Assert
        JsonElement entry = document.GetProperty("filed").EnumerateArray().ShouldHaveSingleItem();
        entry.ShouldSatisfyAllConditions(
            () => entry.GetProperty("id").GetGuid().ShouldBe(filed.Id.Value),
            () => entry.GetProperty("title").GetString().ShouldBe(filed.Title.Value),
            () => entry.GetProperty("summary").GetString().ShouldBe(filed.Summary.Value),
            () => entry.GetProperty("issue_number").GetInt32().ShouldBe(42),
            () => input.SuggestionIds.ShouldContain(filed.Id.Value));
    }

    [Fact]
    public async Task WhenNoSuggestionIsFiled_TheFiledListIsEmpty()
    {
        // Act
        (_, JsonElement document) = await BuildAsync();

        // Assert
        document.GetProperty("filed").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task WhenNoSuggestionIsClosed_TheClosedListIsEmpty()
    {
        // Act
        (_, JsonElement document) = await BuildAsync();

        // Assert
        document.GetProperty("closed").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task WhenASuggestionIsClosed_ItsEntryCarriesTitleStateReasonAndTime()
    {
        // Arrange
        Suggestion dismissed = Dismissed("Not worth it", RaisedAt.AddDays(1));
        await StoreAsync(dismissed);

        // Act
        (_, JsonElement document) = await BuildAsync();

        // Assert
        JsonElement entry = document.GetProperty("closed").EnumerateArray().ShouldHaveSingleItem();
        entry.ShouldSatisfyAllConditions(
            () => entry.GetProperty("id").GetGuid().ShouldBe(dismissed.Id.Value),
            () => entry.GetProperty("title").GetString().ShouldBe(dismissed.Title.Value),
            () => entry.GetProperty("state").GetString().ShouldBe("dismissed"),
            () => entry.GetProperty("reason").GetString().ShouldBe("Not worth it"),
            () => entry.TryGetProperty("closed_at", out _).ShouldBeTrue());
    }

    [Fact]
    public async Task WhenClosedSuggestionsExceedTheBudget_DropsTheOldestAndTheirIds()
    {
        // Arrange
        string reason = new('x', 400);
        Suggestion[] closed = [.. Enumerable.Range(0, 120).Select(i => Dismissed(reason, RaisedAt.AddDays(1).AddMinutes(i)))];
        await StoreAsync(closed);

        // Act
        (AuditInput input, JsonElement document) = await BuildAsync();

        // Assert
        List<Guid> kept = [.. document.GetProperty("closed").EnumerateArray().Select(e => e.GetProperty("id").GetGuid())];
        kept.ShouldSatisfyAllConditions(
            () => kept.Count.ShouldBeInRange(1, closed.Length - 1),
            () => kept.ShouldBe([.. closed.Reverse().Take(kept.Count).Select(s => s.Id.Value)]),
            () => input.SuggestionIds.ShouldNotContain(closed[0].Id.Value),
            () => System.Text.Encoding.UTF8.GetByteCount(document.GetProperty("closed").GetRawText()).ShouldBeLessThanOrEqualTo(ImprovementThresholds.MaxClosedSuggestionsBytes + kept.Count));
    }

    [Fact]
    public async Task WhenOneClosedSuggestionAloneExceedsTheBudget_KeepsIt()
    {
        // Arrange
        Suggestion large = Dismissed(new string('x', ImprovementThresholds.MaxClosedSuggestionsBytes + 1), RaisedAt.AddDays(1));
        await StoreAsync(large);

        // Act
        (_, JsonElement document) = await BuildAsync();

        // Assert
        document.GetProperty("closed").GetArrayLength().ShouldBe(1);
    }
}
