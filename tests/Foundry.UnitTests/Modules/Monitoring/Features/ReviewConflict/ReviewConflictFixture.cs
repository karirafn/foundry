using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.ReviewConflict;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// A repository on an in-memory SQLite database wired with the real review conflict check, its completion handler and
/// its queries; the provider, Branch Rebaser and Issues queries are test doubles.
/// </summary>
internal sealed class ReviewConflictFixture : IAsyncDisposable
{
    public const string DefaultHead = "d000000000000000000000000000000000000001";
    public const string MovedDefaultHead = "d000000000000000000000000000000000000002";

    public static readonly DateTimeOffset Entered = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    public ReviewConflictFixture(bool rebaseAfterRun = true)
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        DbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        DbContext.Database.EnsureCreated();

        Repository = MonitoredRepository.Create(
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            "github.com",
            null,
            rebaseAfterRun: rebaseAfterRun).ValueOrThrow();
        DbContext.Set<MonitoredRepository>().Add(Repository);
        DbContext.SaveChanges();

        Provider.DefaultHead = Result<BranchHead>.Ok(new BranchHead.Present(DefaultHead));
    }

    public FoundryDbContext DbContext { get; }

    public MonitoredRepository Repository { get; }

    public ReviewIssuePollQueries IssuePollQueries { get; } = new();

    public IssueSummaryQueries IssueQueries { get; } = new();

    public StubReviewCycleQueries ReviewCycle { get; } = new();

    public DefaultHeadProvider Provider { get; } = new();

    public RecordingCheckRebaser Rebaser { get; } = new();

    public CapturingIntegrationEventDispatcher Dispatcher { get; } = new();

    public RecordingProcessor Processor { get; } = new();

    public WebhookNudgeQueue NudgeQueue { get; } = new(NullLogger<WebhookNudgeQueue>.Instance);

    public static string Head(int number, int version = 1) => $"{number:D4}{version:D36}";

    /// <summary>Puts issue <paramref name="number"/> in review, and in the review cycle.</summary>
    public ReviewIssueInfo InReview(int number, int minutesAfterEntry = 0, string? verifiedHead = null, int conflictAttempts = 0)
    {
        ReviewIssueInfo issue = new(
            number,
            $"https://github.com/owner/repo/pull/{number}",
            Entered,
            verifiedHead ?? Head(number),
            ChecksPassed: true,
            IsPullRequestMarkedReady: true,
            BranchName: $"feat/{number}-thing",
            EnteredReviewAt: Entered.AddMinutes(minutesAfterEntry),
            RebaseConflictAttempts: conflictAttempts,
            RebaseConflictAttemptLimit: 2);
        IssuePollQueries.ReviewIssues.RemoveAll(i => i.IssueNumber == number);
        IssuePollQueries.ReviewIssues.Add(issue);
        ReviewCycle.IssueNumbers.Add(number);
        return issue;
    }

    /// <summary>Moves issue <paramref name="number"/> out of review but keeps it in the review cycle (a revision).</summary>
    public void InRevision(int number)
    {
        IssuePollQueries.ReviewIssues.RemoveAll(i => i.IssueNumber == number);
        ReviewCycle.IssueNumbers.Add(number);
    }

    /// <summary>Moves issue <paramref name="number"/> out of the review cycle (merged, closed, failed).</summary>
    public void LeftReview(int number)
    {
        IssuePollQueries.ReviewIssues.RemoveAll(i => i.IssueNumber == number);
        ReviewCycle.IssueNumbers.Remove(number);
    }

    public ReviewConflictCheckStep Step() =>
        new(IssuePollQueries, Store(), Rebaser, Dispatcher, NullLogger<ReviewConflictCheckStep>.Instance);

    public ReviewConflictCheckCompletedHandler Handler() =>
        new(
            DbContext,
            IssuePollQueries,
            Store(),
            Dispatcher,
            NudgeQueue,
            new FakeTimeProvider(Now),
            NullLogger<ReviewConflictCheckCompletedHandler>.Instance);

    public ReviewConflictQueries Queries() => new(DbContext, ReviewCycle);

    public Task RunStepAsync() =>
        Step().RunAsync(Repository, Provider, TestContext.Current.CancellationToken);

    /// <summary>Delivers the result of the last requested check of <paramref name="number"/>.</summary>
    public Task CompleteAsync(int number, BranchRebaseOutcome outcome, string? checkKey = null) =>
        Handler().HandleAsync(
            new BranchRebaseCompleted(
                Repository.Id,
                number,
                default,
                outcome,
                checkKey ?? Rebaser.Checks.Last(c => c.IssueNumber == number).CheckKey),
            TestContext.Current.CancellationToken);

    /// <summary>
    /// Records a conflict of issue <paramref name="number"/> that takes the free slot in a second scope on the same
    /// database, the way a concurrent completion handler does.
    /// </summary>
    public async Task TakeSlotInAnotherScopeAsync(int number)
    {
        await using FoundryDbContext other = new(
            new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        ReviewConflictQueueStore store = new(other, ReviewCycle, Processor, NullLogger<ReviewConflictQueueStore>.Instance);
        ReviewIssueInfo issue = IssuePollQueries.ReviewIssues.Single(i => i.IssueNumber == number);
        LoadedReviewConflictQueue loaded = await store.LoadAsync(Repository.Id, TestContext.Current.CancellationToken);
        RecordedCheck recorded = loaded.Queue.Record(
            [issue],
            issue,
            ReviewConflictPair.Of(issue.VerifiedHeadSha!, DefaultHead),
            ReviewConflictOutcome.Conflict,
            Now);
        recorded.TookSlot.ShouldBeTrue();
        if (recorded.IsNew)
        {
            store.Add(recorded.Row);
        }

        (await store.SaveAsync(loaded, TestContext.Current.CancellationToken)).ShouldBe(ReviewConflictSave.Saved);
    }

    public IReadOnlyList<ReviewPullRequestConflicted> Conflicted() =>
        Dispatcher.DispatchedEvents.OfType<ReviewPullRequestConflicted>().ToList();

    public List<ReviewConflictCheck> Rows()
    {
        DbContext.ChangeTracker.Clear();
        return DbContext.Set<ReviewConflictCheck>().AsNoTracking().OrderBy(c => c.IssueNumber).ToList();
    }

    public List<Nudge> DrainNudges()
    {
        List<Nudge> nudges = [];
        while (NudgeQueue.Reader.TryRead(out Nudge nudge))
        {
            nudges.Add(nudge);
        }

        return nudges;
    }

    public async ValueTask DisposeAsync()
    {
        await DbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private ReviewConflictQueueStore Store() =>
        new(DbContext, ReviewCycle, Processor, NullLogger<ReviewConflictQueueStore>.Instance);
}

/// <summary>An <see cref="IIntegrationEventProcessor"/> that records the events delivered directly.</summary>
internal sealed class RecordingProcessor : IIntegrationEventProcessor
{
    public List<IIntegrationEvent> Processed { get; } = [];

    public Task ProcessAsync(Guid eventId, IIntegrationEvent @event, CancellationToken cancellationToken)
    {
        Processed.Add(@event);
        return Task.CompletedTask;
    }
}
