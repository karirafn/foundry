using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Metrics;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

/// <summary>
/// Builds runs through the production state transitions over an in-memory database and reads the figures the query
/// returns for one day's window.
/// </summary>
public abstract class WorkerMetricsQueriesFixture : IAsyncDisposable
{
    protected static readonly DateTimeOffset WindowStart = new(2026, 11, 24, 0, 0, 0, TimeSpan.Zero);
    protected static readonly DateTimeOffset WindowEnd = WindowStart.AddDays(1);
    protected static readonly DateTimeOffset T0 = WindowStart.AddHours(9);

    private readonly SqliteConnection _connection;

    protected WorkerMetricsQueriesFixture()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        Db = new FoundryDbContext(options);
        Db.Database.EnsureCreated();
        Sut = new WorkerMetricsQueries(Db);
    }

    protected FoundryDbContext Db { get; }

    protected IWorkerMetricsQueries Sut { get; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        await _connection.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>A run of <paramref name="role"/> that began from a claim when <paramref name="context"/> is given.</summary>
    protected static StartingRun Starting(
        WorkerRole? role = null,
        IssueId? issueId = null,
        RunModel? runModel = null,
        DispatchContext? context = null)
    {
        IssueId issue = issueId ?? IssueId.New();
        WorkerRunId runId = WorkerRunId.New();
        ClaimedIssueDispatch? claim = context is null
            ? null
            : new ClaimedIssueDispatch(
                issue,
                runId,
                1,
                "Test issue",
                "owner/repo",
                new Uri("https://github.com/owner/repo.git"),
                BranchName.From("feat/1-test-issue"),
                MonitoredRepositoryId.New(),
                new WorkerProvider.GitHub(),
                context,
                "https://api.github.com/repos/owner/repo/issues/1");

        return StartingRun.Begin(issue, runId, role, runModel: runModel, claim: claim);
    }

    protected static ActiveRun Active(
        WorkerRole? role = null,
        IssueId? issueId = null,
        RunModel? runModel = null,
        DispatchContext? context = null,
        ToolErrorCounts? toolErrors = null,
        LanguageLoads? languageLoads = null)
    {
        ActiveRun active = Starting(role, issueId, runModel, context)
            .Activate(ContainerId.From("container-test"), BranchName.From("feat/1-test-issue"), MonitoredRepositoryId.New());
        if (toolErrors is not null)
        {
            active.RecordToolErrors(toolErrors);
        }

        if (languageLoads is not null)
        {
            active.RecordLanguageLoads(languageLoads);
        }

        return active;
    }

    protected Task<CompletedRun> CompleteAsync(
        ActiveRun active,
        DateTimeOffset at,
        RunResultSummary? summary = null,
        RunVerdict? verdict = null,
        RecordedReviewVerdict? reviewVerdict = null) =>
        SeedAsync(
            active.Complete(0, branchName: null, pullRequestUrl: null, summary, verdict, reviewVerdict: reviewVerdict),
            nameof(CompletedRun.CompletedAt),
            at);

    protected Task<CompletedRun> CompleteCarriedAsync(StartingRun starting, RecordedReviewVerdict carried, DateTimeOffset at) =>
        SeedAsync(starting.CompleteCarried(carried), nameof(CompletedRun.CompletedAt), at);

    protected Task<FailedRun> FailAsync(
        ActiveRun active,
        DateTimeOffset at,
        FailureReason? reason = null,
        RunResultSummary? summary = null,
        RunVerdict? verdict = null) =>
        SeedAsync(
            active.Fail(reason ?? new FailureReason.NonZeroExit(1), branchNameOrNull: null, resultSummary: summary, verdict: verdict),
            nameof(FailedRun.FailedAt),
            at);

    protected async Task SeedInFlightAsync(WorkerRun run)
    {
        Db.Set<WorkerRun>().Add(run);
        await Db.SaveChangesAsync(Ct);
        Db.ChangeTracker.Clear();
    }

    protected async Task SeedSessionAsync(DateTimeOffset startedAt, DateTimeOffset lastSeenAt)
    {
        HostSession session = HostSession.Open(startedAt);
        session.Heartbeat(lastSeenAt);
        Db.Set<HostSession>().Add(session);
        await Db.SaveChangesAsync(Ct);
    }

    protected static RunResultSummary Summary(
        int turns = 10,
        decimal? cost = 1.5m,
        long? input = 100,
        long? cacheRead = 1000,
        long? cacheCreation = 200,
        long? output = 50) =>
        RunResultSummary.Create(null, "success", false, 60_000, turns, cost, new TokenUsage(input, cacheRead, cacheCreation, output));

    protected Task<WorkerRunMetrics> MetricsAsync() => Sut.GetRunMetricsAsync(WindowStart, WindowEnd, Ct);

    protected static WorkerMetric Metric(WorkerRunMetrics metrics, WorkerMetricDefinition definition) =>
        metrics.Metrics.Single(metric => metric.Id == definition.Id);

    private async Task<TRun> SeedAsync<TRun>(TRun run, string endedAtProperty, DateTimeOffset at)
        where TRun : WorkerRun
    {
        Db.Set<WorkerRun>().Add(run);
        await Db.SaveChangesAsync(Ct);

        // A run's terminal time is the wall clock when it ended, so a seeded run's time is set on its row.
        Db.Entry(run).Property(endedAtProperty).CurrentValue = at;
        await Db.SaveChangesAsync(Ct);
        Db.ChangeTracker.Clear();
        return run;
    }
}
