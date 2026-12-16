using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Domain.Vetting;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Suggestions.SuggestionSummariesTests;

public sealed class DescribeAsync : IAsyncDisposable
{
    private static readonly Guid PostmortemRun = Guid.Parse("0196f0a2-0000-7000-8000-000000000201");
    private static readonly Guid RetrospectiveRun = Guid.Parse("0196f0a2-0000-7000-8000-000000000202");
    private static readonly Guid IssueGuid = Guid.Parse("0196f0a2-0000-7000-8000-000000000203");
    private static readonly Guid FirstVettingRun = Guid.Parse("0196f0a2-0000-7000-8000-000000000204");
    private static readonly Guid SecondVettingRun = Guid.Parse("0196f0a2-0000-7000-8000-000000000205");
    private const int IssueNumber = 1519;

    private readonly SqliteConnection _connection;
    private readonly CountingFinishedIssues _finishedIssues = new();
    private readonly RecordingSuggestionBroadcaster _broadcaster = new();

    public DescribeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenAPostmortemRaisedIt_TheOriginNamesTheRoleTheTimeTheRunAndTheIssue()
    {
        // Arrange
        await SeedPostmortemAsync(PostmortemRun, IssueGuid);
        _finishedIssues.Resolve(IssueGuid, IssueNumber);
        Suggestion suggestion = await StoreAsync(ImprovementRole.Postmortem, PostmortemRun, RaisedAt);

        // Act
        SuggestionSummary summary = await DescribeStoredAsync(suggestion.Id);

        // Assert
        summary.ShouldSatisfyAllConditions(
            () => summary.Summary.ShouldBe("Runs guess the test command."),
            () => summary.Origin.ShouldBe(new SuggestionOrigin("postmortem", RaisedAt, PostmortemRun, IssueNumber)));
    }

    [Fact]
    public async Task WhenARetrospectiveRaisedIt_TheOriginNamesNoIssue()
    {
        // Arrange
        Suggestion suggestion = await StoreAsync(ImprovementRole.Retrospective, RetrospectiveRun, RaisedAt);

        // Act
        SuggestionSummary summary = await DescribeStoredAsync(suggestion.Id);

        // Assert
        summary.Origin.ShouldBe(new SuggestionOrigin("retrospective", RaisedAt, RetrospectiveRun, null));
    }

    [Fact]
    public async Task WhenThePostmortemsIssueNoLongerResolves_TheOriginKeepsTheRoleAndTimeWithNoIssue()
    {
        // Arrange
        await SeedPostmortemAsync(PostmortemRun, IssueGuid);
        Suggestion suggestion = await StoreAsync(ImprovementRole.Postmortem, PostmortemRun, RaisedAt);

        // Act
        SuggestionSummary summary = await DescribeStoredAsync(suggestion.Id);

        // Assert
        summary.Origin.ShouldBe(new SuggestionOrigin("postmortem", RaisedAt, PostmortemRun, null));
    }

    [Fact]
    public async Task WhenNoPostmortemRecordNamesTheRun_TheOriginNamesNoIssue()
    {
        // Arrange
        _finishedIssues.Resolve(IssueGuid, IssueNumber);
        Suggestion suggestion = await StoreAsync(ImprovementRole.Postmortem, PostmortemRun, RaisedAt);

        // Act
        SuggestionSummary summary = await DescribeStoredAsync(suggestion.Id);

        // Assert
        summary.Origin.IssueNumber.ShouldBeNull();
    }

    [Fact]
    public async Task WhenALaterRunCitedIt_TheOriginIsTheEarliestSighting()
    {
        // Arrange
        Suggestion suggestion = await StoreAsync(ImprovementRole.Retrospective, RetrospectiveRun, RaisedAt);
        await CiteAsync(suggestion.Id, PostmortemRun, RaisedAt.AddDays(1));

        // Act
        SuggestionSummary summary = await DescribeStoredAsync(suggestion.Id);

        // Assert
        summary.Origin.ShouldBe(new SuggestionOrigin("retrospective", RaisedAt, RetrospectiveRun, null));
    }

    [Fact]
    public async Task WhenSeveralSuggestionsCameFromOneIssuesPostmortems_ResolvesThatIssueOnce()
    {
        // Arrange
        Guid secondRun = Guid.NewGuid();
        await SeedPostmortemAsync(PostmortemRun, IssueGuid);
        await SeedPostmortemAsync(secondRun, IssueGuid);
        _finishedIssues.Resolve(IssueGuid, IssueNumber);
        Suggestion first = await StoreAsync(ImprovementRole.Postmortem, PostmortemRun, RaisedAt);
        Suggestion second = await StoreAsync(ImprovementRole.Postmortem, secondRun, RaisedAt);

        // Act
        IReadOnlyList<SuggestionSummary> summaries = await DescribeStoredAsync(first.Id, second.Id);

        // Assert
        summaries.ShouldSatisfyAllConditions(
            () => summaries.Select(s => s.Origin.IssueNumber).ShouldBe([IssueNumber, IssueNumber]),
            () => _finishedIssues.Calls.ShouldBe(1));
    }

    [Fact]
    public async Task WhenAVerdictChangesASuggestion_TheBroadcastCarriesTheSameSummaryAndOriginAsTheListRow()
    {
        // Arrange
        await SeedPostmortemAsync(PostmortemRun, IssueGuid);
        _finishedIssues.Resolve(IssueGuid, IssueNumber);
        Suggestion suggestion = await StoreAsync(ImprovementRole.Postmortem, PostmortemRun, RaisedAt);

        // Act
        await CiteAsync(suggestion.Id, RetrospectiveRun, RaisedAt.AddDays(1));

        // Assert
        SuggestionSummary broadcast = _broadcaster.Sent[^1];
        await using FoundryDbContext dbContext = CreateDbContext();
        ListSuggestions.Response page = await ListSuggestions.ListAsync(
            new ListSuggestions.Filter([], null, null, null, 0, ListSuggestions.DefaultLimit),
            dbContext,
            Summaries(dbContext),
            Ct);
        SuggestionSummary row = page.Items.ShouldHaveSingleItem();
        (broadcast.Id, broadcast.Summary, broadcast.Origin).ShouldBe((row.Id, row.Summary, row.Origin));
    }

    [Fact]
    public async Task WhenTheVetterReworkedIt_ListsEveryVersionInRoundOrderWithItsReasonAndRun()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        suggestion.ApplyVettingVerdict(
            suggestion.CurrentVettingId!.Value, FirstVettingRun, Rework("First rework"), RaisedAt.AddHours(2)).ShouldBeTrue();
        suggestion.ApplyVettingVerdict(
            suggestion.CurrentVettingId!.Value, SecondVettingRun, Rework("Second rework"), RaisedAt.AddHours(3)).ShouldBeTrue();
        await StoreAsync(suggestion);

        // Act
        SuggestionSummary summary = await DescribeStoredAsync(suggestion.Id);

        // Assert
        summary.Versions.Select(v => (v.Round, v.Title, v.VetterReason, v.VettingRunId)).ShouldBe(
        new (int, string, string?, Guid?)[]
        {
            (0, "Name the test command in the issue template", null, null),
            (1, "First rework title", "First rework", FirstVettingRun),
            (2, "Second rework title", "Second rework", SecondVettingRun),
        });
    }

    [Fact]
    public async Task WhenTheVetterDismissedIt_NamesTheDismissingRun()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        suggestion.ApplyVettingVerdict(
            suggestion.CurrentVettingId!.Value,
            FirstVettingRun,
            Verdict(SuggestionVettingVerdicts.Dismiss, "The premise is false."),
            RaisedAt.AddHours(2)).ShouldBeTrue();
        await StoreAsync(suggestion);

        // Act
        SuggestionSummary summary = await DescribeStoredAsync(suggestion.Id);

        // Assert
        (summary.State, summary.StateReason, summary.StateWorkerRunId)
            .ShouldBe(("dismissed", "The premise is false.", (Guid?)FirstVettingRun));
    }

    [Fact]
    public async Task WhenAPersonDismissedIt_NamesNoRun()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        suggestion.Dismiss(Text("Not worth it."), RaisedAt.AddHours(2))
            .ShouldBeTrue();
        await StoreAsync(suggestion);

        // Act
        SuggestionSummary summary = await DescribeStoredAsync(suggestion.Id);

        // Assert
        (summary.State, summary.StateWorkerRunId).ShouldBe(("dismissed", (Guid?)null));
    }

    private static Suggestion RaiseInVetting()
    {
        Suggestion suggestion = TakeIn(ImprovementRole.Retrospective, Proposing(Proposal()), [Entry("e1")], at: RaisedAt, workerRunId: RetrospectiveRun)
            .Raised.ShouldHaveSingleItem();
        suggestion.EnterVetting(RaisedAt.AddHours(1), "routed through vetting", workerRunId: null).ShouldBeTrue();
        return suggestion;
    }

    private static VettingVerdict Verdict(string verdict, string reason, SuggestionVettingRework? reworked = null) =>
        VettingVerdict.Parse(verdict, reason, reworked).ShouldBeOfType<Result<VettingVerdict>.Success>().Value;

    private static VettingVerdict Rework(string reason) =>
        Verdict(
            SuggestionVettingVerdicts.Rework,
            reason,
            new SuggestionVettingRework(
                $"{reason} title",
                $"{reason} summary",
                $"{reason} change",
                [$"{reason} criterion"],
                SuggestionVettingTargets.Foundry,
                []));

    private async Task StoreAsync(Suggestion suggestion)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<Suggestion>().Add(suggestion);
        await dbContext.SaveChangesAsync(Ct);
    }

    private FoundryDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);

    private SuggestionSummaries Summaries(DbContext dbContext) =>
        new(new RecordingSuggestionBroadcaster.StubRepositoryList([]), dbContext, _finishedIssues);

    private async Task<IReadOnlyList<SuggestionSummary>> DescribeStoredAsync(params SuggestionId[] ids)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        List<Suggestion> suggestions = await dbContext.Set<Suggestion>().AsNoTracking().Where(s => ids.Contains(s.Id)).ToListAsync(Ct);
        return await Summaries(dbContext).DescribeAsync([.. ids.Select(id => suggestions.Single(s => s.Id == id))], Ct);
    }

    private async Task<SuggestionSummary> DescribeStoredAsync(SuggestionId id) => (await DescribeStoredAsync([id]))[0];

    private async Task SeedPostmortemAsync(Guid runId, Guid issueId)
    {
        Postmortem postmortem = Postmortem.Request(PostmortemId.New(), issueId, Guid.NewGuid(), RaisedAt.AddHours(-1));
        postmortem.Claim(runId).ShouldBeTrue();

        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<Postmortem>().Add(postmortem);
        await dbContext.SaveChangesAsync(Ct);
    }

    private async Task<Suggestion> StoreAsync(ImprovementRole role, Guid runId, DateTimeOffset at)
    {
        Suggestion suggestion = TakeIn(role, Proposing(Proposal()), [Entry("e1", [Guid.NewGuid()])], at: at, workerRunId: runId)
            .Raised.ShouldHaveSingleItem();

        await using FoundryDbContext dbContext = CreateDbContext();
        dbContext.Set<Suggestion>().Add(suggestion);
        await dbContext.SaveChangesAsync(Ct);
        return suggestion;
    }

    private async Task CiteAsync(SuggestionId id, Guid runId, DateTimeOffset at)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        Suggestion suggestion = await dbContext.Set<Suggestion>().SingleAsync(s => s.Id == id, Ct);
        IntakeResult result = TakeIn(
            ImprovementRole.Retrospective,
            Citing(new SuggestionCitation(id.Value, ["e1"], null)),
            [Entry("e1", [Guid.NewGuid()])],
            stored: [suggestion],
            at: at,
            workerRunId: runId);
        result.Drops.ShouldBeEmpty();
        await _broadcaster.UpdatesFor(dbContext, _finishedIssues).SaveAsync(Ct);
    }

    private sealed class CountingFinishedIssues : IFinishedIssueQueries
    {
        private readonly Dictionary<Guid, int> _numbers = [];

        public int Calls { get; private set; }

        public void Resolve(Guid issueId, int issueNumber) => _numbers[issueId] = issueNumber;

        public Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_numbers.TryGetValue(issueId.Value, out int number)
                ? new FinishedIssueDispatch(
                    issueId,
                    number,
                    "Title",
                    "owner/repo",
                    new Uri("https://example.test/owner/repo.git"),
                    MonitoredRepositoryId.From(Guid.NewGuid()),
                    new WorkerProvider.GitHub(),
                    "https://example.test/api/issues/1",
                    [],
                    [],
                    false)
                : null);
        }
    }
}
