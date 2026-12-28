using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Restores;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestoreQueriesTests;

public abstract class QueriesTestBase : IAsyncDisposable
{
    protected static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    protected static readonly IssueId Issue = IssueId.New();

    protected const int IssueNumber = 42;

    protected static readonly CommitSha Head = CommitSha.From("4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9");

    private static readonly DateTimeOffset ExitedAt = new(2026, 12, 17, 8, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    protected QueriesTestBase()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        DbContext = new FoundryDbContext(options);
        DbContext.Database.EnsureCreated();
    }

    protected FoundryDbContext DbContext { get; }

    private protected RevertedFileRestoreQueries Queries() => new(DbContext, new KnownIssues((RepositoryId, IssueNumber, Issue)));

    public async ValueTask DisposeAsync()
    {
        await DbContext.DisposeAsync();
        await _connection.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected async Task SaveAsync(params object[] entities)
    {
        DbContext.AddRange(entities);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    /// <summary>A published run of <paramref name="issueId"/> whose Diff gate reverted <paramref name="files"/>.</summary>
    protected static CompletedRun RunReverting(IssueId issueId, string? pullRequestUrl, params RevertedFile[] files)
    {
        StartingRun starting = StartingRun.Begin(issueId, WorkerRunId.New());
        starting.RecordPreparedBase(new RunBase(Head, null), RepositoryId);
        ActiveRun active = starting.Activate(ContainerId.From("container-restore"), BranchName.From("feat/42-add-font"), RepositoryId);
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, ExitedAt),
            containerOutput: "log tail",
            RunVerdict.Done([]),
            new RunPullRequestText("Add font", new RunPullRequestDescription(null, ["Body"], ["dotnet test: passed."], [], null)));
        publishing.RecordPublished(new PublishResult.Published(Head, 1, ["feat: add font"], files, []), ExitedAt);
        return publishing.Complete(0, BranchName.From("feat/42-add-font"), pullRequestUrl is null ? null : PullRequestUrl.From(pullRequestUrl));
    }

    private sealed class KnownIssues(params (MonitoredRepositoryId RepositoryId, int Number, IssueId Id)[] issues) : IIssueIdQueries
    {
        public Task<IssueId?> FindAsync(MonitoredRepositoryId repositoryId, int issueNumber, CancellationToken cancellationToken) =>
            Task.FromResult(issues.Where(issue => issue.RepositoryId == repositoryId && issue.Number == issueNumber)
                .Select(issue => (IssueId?)issue.Id)
                .FirstOrDefault());
    }
}
