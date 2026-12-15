using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives;

public sealed class AuditInputBuilderTests : RetrospectiveDatabase
{
    private static readonly MetricEntry E1 = Entry("e1");

    private static readonly DateTimeOffset Now = RaisedAt.AddDays(10);

    private readonly StubFrictionNotes _friction = new();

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
        AuditInput input = await new AuditInputBuilder(dbContext, new NoRepositories(), new NullGlobalSettingsQueries(), _friction)
            .BuildAsync(Now, Ct);
        return (input, JsonElement.Parse(input.SuggestionsJson));
    }

    private async Task<List<FrictionGroup>> BuildFrictionAsync()
    {
        (AuditInput input, _) = await BuildAsync();
        JsonElement document = JsonElement.Parse(input.FrictionJson.ShouldNotBeNull());
        return [.. document.GetProperty("groups").EnumerateArray().Select(group => new FrictionGroup(
            group.GetProperty("category").GetString()!,
            group.GetProperty("entry_id").GetString()!,
            [.. group.GetProperty("notes").EnumerateArray().Select(note => note.GetProperty("run_id").GetGuid())]))];
    }

    private static FrictionNote Note(string category, DateTimeOffset endedAt, string? text = null) =>
        new(
            WorkerRunId.New(),
            "implement",
            Guid.NewGuid(),
            MonitoredRepositoryId.New(),
            category,
            text ?? new string('n', 180),
            endedAt);

    private sealed record FrictionGroup(string Category, string EntryId, IReadOnlyList<Guid> RunIds);

    private sealed class StubFrictionNotes : IWorkerMetricsQueries
    {
        public List<FrictionNote> Notes { get; } = [];

        public (DateTimeOffset From, DateTimeOffset To)? Window { get; private set; }

        public Task<IReadOnlyList<FrictionNote>> GetFrictionNotesAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken)
        {
            Window = (from, to);
            return Task.FromResult<IReadOnlyList<FrictionNote>>(Notes);
        }

        public Task<WorkerRunMetrics> GetRunMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DispatchPauseHistory> GetDispatchPauseIntervalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DowntimeHistory> GetDowntimeIntervalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SlotSpanHistory> GetSlotSpansAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ReviewApproval>> GetReviewApprovalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ReviewedChange>> GetLatestReviewedChangesAsync(
            IReadOnlyCollection<Guid> issueIds,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DateTimeOffset?> GetFirstRunCreatedAtAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static Suggestion Dismissed(string reason, DateTimeOffset at)
    {
        Suggestion suggestion = Raise(E1);
        suggestion.Dismiss(Text(reason), at).ShouldBeTrue();
        return suggestion;
    }

    [Fact]
    public async Task WhenASuggestionIsInVetting_ListsItAmongTheOpenOnesWithItsStateAndGivesItsId()
    {
        // Arrange
        Suggestion open = Raise(E1);
        Suggestion vetting = Raise(E1);
        vetting.EnterVetting(RaisedAt.AddHours(1), "routed through vetting", workerRunId: null).ShouldBeTrue();
        await StoreAsync(open, vetting);

        // Act
        (AuditInput input, JsonElement document) = await BuildAsync();

        // Assert
        Dictionary<Guid, string?> states = document.GetProperty("open").EnumerateArray()
            .ToDictionary(e => e.GetProperty("id").GetGuid(), e => e.GetProperty("state").GetString());
        states.ShouldSatisfyAllConditions(
            () => states[open.Id.Value].ShouldBe("open"),
            () => states[vetting.Id.Value].ShouldBe("vetting"),
            () => input.SuggestionIds.ShouldContain(vetting.Id.Value));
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

    [Fact]
    public async Task WhenNoFrictionNoteIsInTheWindow_GivesNoFrictionDocument()
    {
        // Act
        (AuditInput input, _) = await BuildAsync();

        // Assert
        input.FrictionJson.ShouldBeNull();
    }

    [Fact]
    public async Task ReadsTheNotesOfThePacketsThirtyDayWindow()
    {
        // Act
        await BuildAsync();

        // Assert
        _friction.Window.ShouldBe((Now.AddDays(-30), Now));
    }

    [Fact]
    public async Task GroupsNotesByCategoryNamingTheirEntryIdNewestFirst()
    {
        // Arrange
        FrictionNote olderTool = Note("missing_tool", Now.AddDays(-3));
        FrictionNote newerTool = Note("missing_tool", Now.AddDays(-1));
        FrictionNote slow = Note("slow_feedback", Now.AddDays(-2));
        _friction.Notes.AddRange([olderTool, slow, newerTool]);

        // Act
        List<FrictionGroup> groups = await BuildFrictionAsync();

        // Assert
        groups.Select(g => (g.Category, g.EntryId, string.Join(",", g.RunIds))).ShouldBe([
            ("missing_tool", WorkerMetricIds.Friction("missing_tool").Id, $"{newerTool.RunId.Value},{olderTool.RunId.Value}"),
            ("slow_feedback", WorkerMetricIds.Friction("slow_feedback").Id, $"{slow.RunId.Value}"),
        ]);
    }

    [Fact]
    public async Task ANoteCarriesItsRunRoleIssueRepositoryTextAndTime()
    {
        // Arrange
        FrictionNote note = Note("environment", Now.AddDays(-1), "The container had no network.");
        _friction.Notes.Add(note);

        // Act
        (AuditInput input, _) = await BuildAsync();

        // Assert
        JsonElement entry = JsonElement.Parse(input.FrictionJson.ShouldNotBeNull())
            .GetProperty("groups")[0].GetProperty("notes").EnumerateArray().ShouldHaveSingleItem();
        entry.ShouldSatisfyAllConditions(
            () => entry.GetProperty("run_id").GetGuid().ShouldBe(note.RunId.Value),
            () => entry.GetProperty("role").GetString().ShouldBe("implement"),
            () => entry.GetProperty("issue_id").GetGuid().ShouldBe(note.IssueId!.Value),
            () => entry.GetProperty("repository_id").GetGuid().ShouldBe(note.RepositoryId!.Value.Value),
            () => entry.GetProperty("note").GetString().ShouldBe("The container had no network."),
            () => entry.GetProperty("ended_at").GetDateTimeOffset().ShouldBe(note.EndedAt));
    }

    [Fact]
    public async Task WhenOneCategoryHoldsEveryNote_ItFillsTheBudgetAloneNewestFirst()
    {
        // Arrange
        FrictionNote[] notes = [.. Enumerable.Range(0, 1000).Select(i => Note("environment", Now.AddDays(-20).AddMinutes(i)))];
        _friction.Notes.AddRange(notes);

        // Act
        (AuditInput input, _) = await BuildAsync();

        // Assert
        JsonElement kept = JsonElement.Parse(input.FrictionJson.ShouldNotBeNull()).GetProperty("groups")[0].GetProperty("notes");
        List<Guid> runIds = [.. kept.EnumerateArray().Select(note => note.GetProperty("run_id").GetGuid())];
        runIds.ShouldSatisfyAllConditions(
            () => runIds.ShouldBe([.. notes.Reverse().Take(runIds.Count).Select(note => note.RunId.Value)]),
            () => System.Text.Encoding.UTF8.GetByteCount(kept.GetRawText())
                .ShouldBeInRange(ImprovementThresholds.MaxFrictionNotesBytes - 512, ImprovementThresholds.MaxFrictionNotesBytes + runIds.Count));
    }

    [Fact]
    public async Task WhenACategoryHasOneOldNote_ItIsKeptBesideAFullCategory()
    {
        // Arrange
        _friction.Notes.AddRange(Enumerable.Range(0, 1000).Select(i => Note("environment", Now.AddDays(-20).AddMinutes(i))));
        FrictionNote lone = Note("unclear_spec", Now.AddDays(-29));
        _friction.Notes.Add(lone);

        // Act
        List<FrictionGroup> groups = await BuildFrictionAsync();

        // Assert
        groups.Single(g => g.Category == "unclear_spec").RunIds.ShouldBe([lone.RunId.Value]);
    }

    [Fact]
    public async Task WhenOneNoteAloneExceedsTheBudget_KeepsIt()
    {
        // Arrange
        FrictionNote large = Note("other", Now.AddDays(-1), new string('x', ImprovementThresholds.MaxFrictionNotesBytes + 1));
        FrictionNote older = Note("other", Now.AddDays(-2));
        _friction.Notes.AddRange([large, older]);

        // Act
        List<FrictionGroup> groups = await BuildFrictionAsync();

        // Assert
        groups.ShouldHaveSingleItem().RunIds.ShouldBe([large.RunId.Value]);
    }
}
