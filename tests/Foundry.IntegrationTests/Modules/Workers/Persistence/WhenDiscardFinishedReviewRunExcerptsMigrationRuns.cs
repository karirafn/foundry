using System.Text.Json;

using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Persistence;

/// <summary>
/// The DiscardFinishedReviewRunExcerpts migration drops the pipeline log excerpt text from the stored review facts of
/// completed and failed runs, and leaves every other run's facts as they were. Runs locally against SQLite.
/// </summary>
public sealed class WhenDiscardFinishedReviewRunExcerptsMigrationRuns : IAsyncLifetime, IAsyncDisposable
{
    private const string PreviousMigrationId = "20261228194429_AddWorkerRunDescriptionItems";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string PullRequest = "https://gitlab.example.com/acme/app/-/merge_requests/7";
    private const string PipelineUrl = "https://gitlab.example.com/acme/app/-/pipelines/41";
    private const string BuildJobUrl = "https://gitlab.example.com/acme/app/-/jobs/1";
    private const string UnreadableReason = "The pull request has no pipeline on its head commit.";

    // The stored shape of SuppliedReviewFacts written by ReviewValueConverters.SerializeFacts.
    private const string FactsWithExcerpts =
        $$$"""
        {"pullRequestUrl":"{{{PullRequest}}}","reviewedCommit":"{{{Commit}}}","patchId":null,"paths":[],"criteria":[],"addedLines":[],"checksPassed":true,"dependencyScan":null,"pipeline":{"outcome":"read","url":"{{{PipelineUrl}}}","commit":"{{{Commit}}}","jobs":[{"name":"build","status":"success","url":"{{{BuildJobUrl}}}","log":"excerpt","excerpt":"Build succeeded.\n"},{"name":"lint","status":"success","url":null,"log":"omitted","excerpt":null},{"name":"test","status":"failed","url":null,"log":"unreadable","excerpt":null}],"reason":null}}
        """;

    private const string FactsWithUnreadablePipeline =
        $$$"""
        {"pullRequestUrl":"{{{PullRequest}}}","reviewedCommit":"{{{Commit}}}","patchId":null,"paths":[],"criteria":[],"addedLines":[],"checksPassed":true,"dependencyScan":null,"pipeline":{"outcome":"unreadable","url":null,"commit":null,"jobs":null,"reason":"{{{UnreadableReason}}}"}}
        """;

    private const string FactsWithoutPipeline =
        $$$"""
        {"pullRequestUrl":"{{{PullRequest}}}","reviewedCommit":"{{{Commit}}}","patchId":null,"paths":[],"criteria":[],"addedLines":[],"checksPassed":false,"dependencyScan":null}
        """;

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"discard-excerpts-migration-{Guid.NewGuid():N}.db");
    private SqliteConnection _connection = null!;
    private FoundryDbContext _dbContext = null!;

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection, o => o.MigrationsAssembly("Foundry.WebApi"))
            .Options;

        _dbContext = new FoundryDbContext(options, DataProtectionProvider.Create("migration-test"));

        await _dbContext.Database.MigrateAsync(PreviousMigrationId, TestContext.Current.CancellationToken);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
        SqliteConnection.ClearAllPools();

        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public async Task FinishedRunsLoseTheirExcerptTextAndEveryOtherRunIsUnchanged()
    {
        // Arrange
        Guid completed = await InsertCompletedAsync(FactsWithExcerpts);
        Guid failed = await InsertFailedAsync(FactsWithExcerpts);
        Guid active = await InsertActiveAsync(FactsWithExcerpts);
        Guid unreadable = await InsertCompletedAsync(FactsWithUnreadablePipeline);
        Guid withoutPipeline = await InsertCompletedAsync(FactsWithoutPipeline);

        // Act
        await _dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // Assert
        Dictionary<Guid, SuppliedReviewFacts?> facts = await _dbContext.Set<WorkerRun>().AsNoTracking()
            .ToDictionaryAsync(run => run.Id.Value, run => run.SuppliedReviewFacts, TestContext.Current.CancellationToken);
        facts.ShouldSatisfyAllConditions(
            () => facts.Count.ShouldBe(5),
            () => facts[completed].ShouldBe(FactsWith(new PipelineJobLog.Discarded())),
            () => facts[failed].ShouldBe(FactsWith(new PipelineJobLog.Discarded())),
            () => facts[active].ShouldBe(FactsWith(new PipelineJobLog.Excerpt("Build succeeded.\n"))));
        (await StoredFactsAsync(active)).ShouldBe(FactsWithExcerpts);
        (await StoredFactsAsync(unreadable)).ShouldBe(FactsWithUnreadablePipeline);
        (await StoredFactsAsync(withoutPipeline)).ShouldBe(FactsWithoutPipeline);
    }

    [Fact]
    public async Task AFinishedRunsDiscardedJobIsStoredWithNoExcerpt()
    {
        // Arrange
        Guid completed = await InsertCompletedAsync(FactsWithExcerpts);

        // Act
        await _dbContext.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // Assert
        using JsonDocument stored = JsonDocument.Parse(await StoredFactsAsync(completed));
        JsonElement build = stored.RootElement.GetProperty("pipeline").GetProperty("jobs")[0];
        build.ShouldSatisfyAllConditions(
            () => build.GetProperty("log").GetString().ShouldBe("discarded"),
            () => build.GetProperty("excerpt").ValueKind.ShouldBe(JsonValueKind.Null));
    }

    private static SuppliedReviewFacts FactsWith(PipelineJobLog buildLog) =>
        new SuppliedReviewFacts(PullRequestUrl.From(PullRequest), CommitSha.From(Commit), null, [], [], [], checksPassed: true)
            .WithPipeline(new PipelineFacts.Read(
                PipelineUrl,
                CommitSha.From(Commit),
                [
                    new PipelineJob("build", "success", BuildJobUrl, buildLog),
                    new PipelineJob("lint", "success", null, new PipelineJobLog.OmittedByCap()),
                    new PipelineJob("test", "failed", null, new PipelineJobLog.Unreadable()),
                ]));

    private async Task<Guid> InsertCompletedAsync(string facts)
    {
        Guid id = Guid.NewGuid();
        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO worker_runs (id, issue_id, subject_kind, created_at, state, role, exit_code, completed_at, supplied_review_facts)
            VALUES ({id}, {Guid.NewGuid()}, 'claimed_issue', '2026-12-20T10:00:00.0000000+00:00', 'completed', 'review', 0, '2026-12-20T11:00:00.0000000+00:00', {facts})
            """,
            TestContext.Current.CancellationToken);
        return id;
    }

    private async Task<Guid> InsertFailedAsync(string facts)
    {
        Guid id = Guid.NewGuid();
        string reason = JsonSerializer.Serialize<FailureReason>(new FailureReason.ContainerError("docker down"));
        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO worker_runs (id, issue_id, subject_kind, created_at, state, role, failed_at, reason, supplied_review_facts)
            VALUES ({id}, {Guid.NewGuid()}, 'claimed_issue', '2026-12-20T10:00:00.0000000+00:00', 'failed', 'review', '2026-12-20T11:00:00.0000000+00:00', {reason}, {facts})
            """,
            TestContext.Current.CancellationToken);
        return id;
    }

    private async Task<Guid> InsertActiveAsync(string facts)
    {
        Guid id = Guid.NewGuid();
        await _dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO worker_runs (id, issue_id, subject_kind, created_at, state, role, container_id, started_at, supplied_review_facts)
            VALUES ({id}, {Guid.NewGuid()}, 'claimed_issue', '2026-12-20T10:00:00.0000000+00:00', 'active', 'review', 'container-1', '2026-12-20T10:01:00.0000000+00:00', {facts})
            """,
            TestContext.Current.CancellationToken);
        return id;
    }

    private async Task<string> StoredFactsAsync(Guid id)
    {
        await using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = "SELECT supplied_review_facts FROM worker_runs WHERE upper(id) = upper($id)";
        command.Parameters.AddWithValue("$id", id.ToString());
        return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
