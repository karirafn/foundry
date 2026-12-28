using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetIssueDetailAsync_ChecksRun : IAsyncDisposable
{
    private const int IssueNumber = 7;
    private const string VerifiedHead = "4f1c9e2a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
    private const string OlderHead = "1111111111111111111111111111111111111111";

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();
    private static readonly MonitoredRepositoryId OtherRepositoryId = MonitoredRepositoryId.New();
    private static readonly DateTimeOffset StartedAt = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubRepositoryLifecycleSettingsQueries _settings = new();
    private readonly FakeChecksRuns _checksRuns = new();
    private readonly IIssueQueries _sut;

    public GetIssueDetailAsync_ChecksRun()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        StubRepositorySlugQueries slugQueries = new();
        slugQueries.AddSlug(RepositoryId, "owner/example-app");
        slugQueries.AddSlug(OtherRepositoryId, "owner/other-app");
        _settings.Settings[RepositoryId] = RepositoryLifecycleSettings.Default with { ChecksRunByFoundry = true };
        _sut = new IssueQueries(
            _dbContext,
            slugQueries,
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(),
            new NullMergeQueueQueries(),
            new NullReviewConflictQueries(),
            _settings,
            new StubPostmortemStatusQueries(),
            new StubPendingPostmortemQueries(),
            new StubRevertedFileRestoreQueries(),
            _checksRuns,
            _checksRuns,
            TimeProvider.System);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static IssueBuilder Builder() =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithIssueNumber(IssueNumber)
            .WithVerifiedHeadSha(VerifiedHead);

    private static ChecksRunState.Finished Finished(ChecksRunResult result) =>
        new(result, StartedAt.AddSeconds(134), TimeSpan.FromSeconds(134), "142 tests, 1 failure");

    private async Task<IssueDetail> DetailOfAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(issue.Id, TestContext.Current.CancellationToken);
        return result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
    }

    [Fact]
    public async Task WhenTheProviderRunsTheRepositorysChecks_ServesNoChecksRun()
    {
        // Arrange
        _settings.Settings[RepositoryId] = RepositoryLifecycleSettings.Default;
        _checksRuns.With(RepositoryId, VerifiedHead, Finished(new ChecksRunResult.Passed()), IssueNumber);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().Review());

        // Assert
        detail.ChecksRun.ShouldBeNull();
    }

    [Fact]
    public async Task WhenChecksPendingWithAQueuedRun_ServesTheNewestRunAndWhatItWaitsFor()
    {
        // Arrange
        _checksRuns
            .With(RepositoryId, OlderHead, Finished(new ChecksRunResult.Failed(1)), IssueNumber, StartedAt)
            .With(RepositoryId, VerifiedHead, new ChecksRunState.Queued(), IssueNumber, StartedAt.AddMinutes(5));
        _checksRuns.Wait = new ChecksRunWait.ChecksRun(OtherRepositoryId.Value, 12);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().ChecksPending());

        // Assert
        detail.ChecksRun.ShouldBe(new ChecksRunDetails(
            VerifiedHead,
            ChecksRunDetails.QueuedState,
            StartedAt: null,
            Result: null,
            ExitCode: null,
            Fault: null,
            DurationSeconds: null,
            LogTail: null,
            new ChecksRunWaitDetails(ChecksRunWaitDetails.ChecksRunReason, "owner/other-app", 12)));
    }

    [Theory]
    [MemberData(nameof(Waits))]
    public async Task WhenAQueuedRunWaitsForNoOtherRun_ServesTheConditionItWaitsFor(ChecksRunWait wait, string reason)
    {
        // Arrange
        _checksRuns.With(RepositoryId, VerifiedHead, new ChecksRunState.Queued(), IssueNumber);
        _checksRuns.Wait = wait;

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().ChecksPending());

        // Assert
        detail.ChecksRun.ShouldNotBeNull().Wait.ShouldBe(new ChecksRunWaitDetails(reason, null, null));
    }

    public static TheoryData<ChecksRunWait, string> Waits() => new()
    {
        { new ChecksRunWait.Docker(), "docker" },
        { new ChecksRunWait.WorkerImage(), "worker_image" },
        { new ChecksRunWait.ProviderHost(), "provider_host" },
        { new ChecksRunWait.StartingShortly(), "starting_shortly" },
    };

    [Fact]
    public async Task WhenChecksPendingWithARunningRun_ServesWhenItStarted()
    {
        // Arrange
        _checksRuns.With(RepositoryId, VerifiedHead, new ChecksRunState.Running(StartedAt), IssueNumber);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().ChecksPending());

        // Assert
        ChecksRunDetails run = detail.ChecksRun.ShouldNotBeNull();
        run.ShouldSatisfyAllConditions(
            () => run.State.ShouldBe("running"),
            () => run.StartedAt.ShouldBe(StartedAt),
            () => run.Wait.ShouldBeNull());
    }

    [Fact]
    public async Task WhenInReview_ServesTheRunOfTheVerifiedHeadWithItsResult()
    {
        // Arrange
        _checksRuns
            .With(RepositoryId, VerifiedHead, Finished(new ChecksRunResult.Failed(1)), IssueNumber, StartedAt)
            .With(RepositoryId, OlderHead, Finished(new ChecksRunResult.Passed()), IssueNumber, StartedAt.AddMinutes(5));

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().Review());

        // Assert
        detail.ChecksRun.ShouldBe(new ChecksRunDetails(
            VerifiedHead,
            ChecksRunDetails.FinishedState,
            StartedAt,
            "failed",
            ExitCode: 1,
            Fault: null,
            DurationSeconds: 134,
            "142 tests, 1 failure",
            Wait: null));
    }

    [Fact]
    public async Task WhenTheRunHitItsTimeLimit_ServesFailedWithNoExitCode()
    {
        // Arrange
        _checksRuns.With(RepositoryId, VerifiedHead, Finished(new ChecksRunResult.Failed(null)), IssueNumber);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().Review());

        // Assert
        ChecksRunDetails run = detail.ChecksRun.ShouldNotBeNull();
        run.ShouldSatisfyAllConditions(
            () => run.Result.ShouldBe("failed"),
            () => run.ExitCode.ShouldBeNull());
    }

    [Theory]
    [InlineData(ChecksRunFault.CommandNotFound, "command_not_found")]
    [InlineData(ChecksRunFault.OutOfMemory, "out_of_memory")]
    [InlineData(ChecksRunFault.ContainerFailed, "container_failed")]
    [InlineData(ChecksRunFault.BundleFailed, "bundle_failed")]
    [InlineData(ChecksRunFault.SetupFailed, "setup_failed")]
    [InlineData(ChecksRunFault.DaemonFailed, "daemon_failed")]
    [InlineData(ChecksRunFault.NoResult, "no_result")]
    public async Task WhenTheChecksCouldNotRun_ServesTheFaultAsASnakeCaseWord(ChecksRunFault fault, string expected)
    {
        // Arrange
        _checksRuns.With(RepositoryId, VerifiedHead, Finished(new ChecksRunResult.CouldNotRun(fault)), IssueNumber);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().Review());

        // Assert
        ChecksRunDetails run = detail.ChecksRun.ShouldNotBeNull();
        run.ShouldSatisfyAllConditions(
            () => run.Result.ShouldBe("could_not_run"),
            () => run.Fault.ShouldBe(expected));
    }

    [Fact]
    public async Task WhenTheCommitHasNoChecksScript_ServesNoChecksScript()
    {
        // Arrange
        _checksRuns.With(RepositoryId, VerifiedHead, Finished(new ChecksRunResult.NoChecksScript()), IssueNumber);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().Review());

        // Assert
        detail.ChecksRun.ShouldNotBeNull().Result.ShouldBe("no_checks_script");
    }

    [Fact]
    public async Task WhenMarkReadyPending_ServesTheRunOfTheVerifiedHead()
    {
        // Arrange
        _checksRuns.With(RepositoryId, VerifiedHead, Finished(new ChecksRunResult.Passed()), IssueNumber);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().MarkReadyPending());

        // Assert
        detail.ChecksRun.ShouldNotBeNull().Result.ShouldBe("passed");
    }

    [Fact]
    public async Task WhenNotAtAChecksGate_ServesNoChecksRun()
    {
        // Arrange
        _checksRuns.With(RepositoryId, VerifiedHead, Finished(new ChecksRunResult.Passed()), IssueNumber);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().InProgress());

        // Assert
        detail.ChecksRun.ShouldBeNull();
    }
}
