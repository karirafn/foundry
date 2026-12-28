using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Metrics;
using Foundry.Modules.Issues.Infrastructure;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

/// <summary>
/// Builds hand-made transition logs through the production transition path, one saved transition per row, over an
/// in-memory database, and reads the figures the query returns for one day's window.
/// </summary>
public abstract class IssueMetricsQueriesFixture : IAsyncDisposable
{
    protected static readonly DateTimeOffset WindowStart = new(2026, 11, 24, 0, 0, 0, TimeSpan.Zero);
    protected static readonly DateTimeOffset WindowEnd = WindowStart.AddDays(1);
    protected static readonly DateTimeOffset T0 = WindowStart.AddHours(9);

    private const string BranchName = "feat/1-test";
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/1";
    private const string HeadSha = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private readonly SqliteConnection _connection;
    private int _nextIssueNumber = 1;

    protected IssueMetricsQueriesFixture()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        Db = new FoundryDbContext(options);
        Db.Database.EnsureCreated();
        Sut = new IssueMetricsQueries(Db, new NullWorkerRunQueries());
    }

    protected FoundryDbContext Db { get; }

    protected IIssueMetricsQueries Sut { get; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        await _connection.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected IssueBuilder NewIssue(MonitoredRepositoryId? repositoryId = null, DateTimeOffset? at = null) =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId ?? MonitoredRepositoryId.New())
            .WithIssueNumber(_nextIssueNumber++)
            .WithDetectedAt(at ?? T0)
            .WithRunStartedAt(at ?? T0)
            .WithFailedAt(at ?? T0)
            .WithTransitionedAt(at ?? T0);

    protected async Task<TIssue> AddAsync<TIssue>(TIssue issue)
        where TIssue : Issue
    {
        Db.Add(issue);
        await Db.SaveChangesAsync(Ct);
        return issue;
    }

    protected async Task<TNext> StepAsync<TNext>(Issue current, TNext next, TransitionOrigin? origin = null)
        where TNext : Issue
    {
        await Db.TransitionAsync(current, next, origin ?? TransitionOrigin.System, new NullDomainEventDispatcher(), Ct);
        return next;
    }

    /// <summary>
    /// queued at <paramref name="start"/>, in_progress at +10m, rebase_pending at +20m and checks_pending at +25m.
    /// </summary>
    protected async Task<ChecksPendingIssue> ChecksPendingAsync(FreshQueuedIssue queued, DateTimeOffset start)
    {
        await AddAsync(queued);
        InProgressIssue inProgress = await StepAsync(queued, queued.Claim(WorkerRunId.New(), start.AddMinutes(10)));
        RebasePendingIssue rebasePending = await StepAsync(
            inProgress,
            inProgress.MarkRebasePending(BranchName, PullRequestUrl, start, start.AddMinutes(20)));
        return await StepAsync(
            rebasePending,
            rebasePending.MarkChecksPending(new RebaseOutcome.UpToDate(), start.AddMinutes(25)));
    }

    protected Task<ReviewIssue> ToReviewAsync(ChecksPendingIssue checksPending, ChecksOutcome outcome, DateTimeOffset at) =>
        StepAsync(checksPending, checksPending.ToReviewMarkedReady(outcome, HeadSha, at));

    protected Task<RevisionQueuedIssue> FixChecksAsync(ChecksPendingIssue checksPending, DateTimeOffset at) =>
        StepAsync(checksPending, checksPending.FixChecks([new FailingCheck("ci/build", "failure", null)], at));

    /// <summary>revision_in_progress at <paramref name="start"/>, rebase_pending at +5m and checks_pending at +10m.</summary>
    protected async Task<ChecksPendingIssue> RunRevisionAsync(RevisionQueuedIssue revisionQueued, DateTimeOffset start)
    {
        RevisionInProgressIssue inProgress = await StepAsync(revisionQueued, revisionQueued.Claim(WorkerRunId.New(), start));
        RebasePendingIssue rebasePending = await StepAsync(
            inProgress,
            inProgress.MarkRebasePending(start, start.AddMinutes(5)));
        return await StepAsync(
            rebasePending,
            rebasePending.MarkChecksPending(new RebaseOutcome.UpToDate(), start.AddMinutes(10)));
    }

    /// <summary>Clears the newest transition row's actor, as a row written before the actor was recorded reads.</summary>
    protected Task ForgetNewestRowActorAsync() =>
        Db.Database.ExecuteSqlRawAsync(
            "UPDATE issue_step_transitions SET actor = NULL WHERE sequence = (SELECT MAX(sequence) FROM issue_step_transitions)",
            Ct);

    /// <summary>Counts the finished issues as if every auto-retryable failure had <paramref name="consecutiveTransientRuns"/> runs in its streak.</summary>
    protected Task<int> CountFinishedAsync(DateTimeOffset? since, int consecutiveTransientRuns = 0) =>
        new IssueMetricsQueries(Db, new NullWorkerRunQueries(consecutiveTransientRuns)).CountFinishedIssuesAsync(since, Ct);

    protected Task<IssueLifecycleMetrics> MetricsAsync() => Sut.GetLifecycleMetricsAsync(WindowStart, WindowEnd, Ct);

    protected static IssueMetric Metric(IssueLifecycleMetrics metrics, string id, MonitoredRepositoryId? repositoryId = null) =>
        metrics.Metrics.Single(metric => metric.Id == id && metric.RepositoryId == repositoryId);

    protected static IssueMetric Metric(
        IssueLifecycleMetrics metrics,
        IssueMetricDefinition definition,
        MonitoredRepositoryId? repositoryId = null) =>
        Metric(metrics, definition.Id, repositoryId);
}
