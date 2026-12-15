using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Domain.Vetting;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.UnitTests.Modules.Improvement.Features.Retrospectives;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Vetting;

public sealed class VettingInputQueriesTests : RetrospectiveDatabase
{
    private static readonly DateTimeOffset VettingAt = RaisedAt.AddHours(1);

    private async Task<VettingInput?> GetAsync(Suggestion suggestion, Guid vettingId)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await new Foundry.Modules.Improvement.Features.Vetting.VettingInputQueries(dbContext)
            .GetVettingInputAsync(suggestion.Id.Value, vettingId, Ct);
    }

    private static Suggestion InVetting(string title = "Vetted suggestion", MonitoredRepositoryId? target = null)
    {
        Suggestion suggestion = TakeIn(
                ImprovementRole.Postmortem,
                Proposing(Proposal(target: target, title: title)),
                [Entry("e1", repositoryId: target)])
            .Raised.ShouldHaveSingleItem();
        suggestion.EnterVetting(VettingAt, "routed through vetting", workerRunId: null).ShouldBeTrue();
        return suggestion;
    }

    private static Suggestion DismissedByPerson(string title)
    {
        Suggestion suggestion = Raise(Entry("e1"));
        suggestion.Dismiss(Text($"{title} is not wanted"), VettingAt).ShouldBeTrue();
        return suggestion;
    }

    private static Suggestion DismissedByVetter(string title)
    {
        Suggestion suggestion = InVetting(title);
        VettingVerdict dismiss = VettingVerdict.Parse(SuggestionVettingVerdicts.Dismiss, "False premise.", null)
            .ShouldBeOfType<Result<VettingVerdict>.Success>().Value;
        suggestion.ApplyVettingVerdict(suggestion.CurrentVettingId!.Value, Guid.NewGuid(), dismiss, VettingAt.AddHours(1)).ShouldBeTrue();
        return suggestion;
    }

    private static Suggestion ClosedUnmerged(string title)
    {
        Suggestion suggestion = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal(title: title)), [Entry("e1")])
            .Raised.ShouldHaveSingleItem();
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, VettingAt).ShouldBeTrue();
        suggestion.CloseUnmerged(VettingAt.AddHours(2)).ShouldBeTrue();
        return suggestion;
    }

    [Fact]
    public async Task WhenAwaitingTheRequest_ReturnsTheCurrentVersionWithItsCitedEntries()
    {
        // Arrange
        Suggestion suggestion = InVetting();
        await StoreAsync(suggestion);

        // Act
        VettingInput? input = await GetAsync(suggestion, suggestion.CurrentVettingId!.Value);

        // Assert
        input.ShouldNotBeNull();
        using JsonDocument document = JsonDocument.Parse(input.SuggestionJson);
        JsonElement root = document.RootElement;
        root.ShouldSatisfyAllConditions(
            () => input.Round.ShouldBe(0),
            () => input.TargetRepositoryId.ShouldBeNull(),
            () => root.GetProperty("title").GetString().ShouldBe("Vetted suggestion"),
            () => root.GetProperty("acceptance_criteria").GetArrayLength().ShouldBe(1),
            () => root.GetProperty("target").GetString().ShouldBe("foundry"),
            () => root.GetProperty("evidence")[0].GetProperty("entry_id").GetString().ShouldBe("e1"),
            () => root.GetProperty("evidence")[0].GetProperty("definition").GetString().ShouldBe("definition of e1"));
    }

    [Fact]
    public async Task WhenReworked_ReturnsOnlyTheLatestVersionAndNoVetterReason()
    {
        // Arrange
        Suggestion suggestion = InVetting(title: "Original title");
        VettingVerdict rework = VettingVerdict.Parse(
                SuggestionVettingVerdicts.Rework,
                "Secret vetter reason.",
                new SuggestionVettingRework("Reworked title", "Reworked summary", "Reworked change", ["Criterion"], "foundry", []))
            .ShouldBeOfType<Result<VettingVerdict>.Success>().Value;
        suggestion.ApplyVettingVerdict(suggestion.CurrentVettingId!.Value, Guid.NewGuid(), rework, VettingAt).ShouldBeTrue();
        await StoreAsync(suggestion);

        // Act
        VettingInput? input = await GetAsync(suggestion, suggestion.CurrentVettingId!.Value);

        // Assert
        input.ShouldNotBeNull();
        input.ShouldSatisfyAllConditions(
            () => input.Round.ShouldBe(1),
            () => input.SuggestionJson.ShouldContain("Reworked title"),
            () => input.SuggestionJson.ShouldNotContain("Original title"),
            () => input.SuggestionJson.ShouldNotContain("Secret vetter reason."));
    }

    [Fact]
    public async Task WhenTheRequestIsNotCurrent_ReturnsNull()
    {
        // Arrange
        Suggestion suggestion = InVetting();
        await StoreAsync(suggestion);

        // Act
        VettingInput? input = await GetAsync(suggestion, Guid.NewGuid());

        // Assert
        input.ShouldBeNull();
    }

    [Fact]
    public async Task ReturnsPersonDismissalsAndClosedUnmergedButNotVetterDismissals()
    {
        // Arrange
        Suggestion suggestion = InVetting();
        await StoreAsync(
            suggestion,
            DismissedByPerson("Person dismissal"),
            DismissedByVetter("Vetter dismissal"),
            ClosedUnmerged("Closed issue"));

        // Act
        VettingInput? input = await GetAsync(suggestion, suggestion.CurrentVettingId!.Value);

        // Assert
        input.ShouldNotBeNull();
        using JsonDocument document = JsonDocument.Parse(input.DismissalsJson);
        List<(string? Title, string? State, string? Reason)> dismissals = [.. document.RootElement.EnumerateArray()
            .Select(d => (d.GetProperty("title").GetString(), d.GetProperty("state").GetString(), d.GetProperty("reason").GetString()))];
        dismissals.ShouldBe([
            ("Closed issue", "closed_unmerged", "issue closed"),
            ("Name the test command in the issue template", "dismissed", "Person dismissal is not wanted"),
        ]);
    }
}
