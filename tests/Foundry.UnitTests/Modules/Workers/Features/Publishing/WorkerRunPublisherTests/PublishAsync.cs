using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerDispatchServiceTests;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

using WorkerRunCompletedEvent = Foundry.Modules.Workers.Contracts.WorkerRunCompleted;
using WorkerRunFailedEvent = Foundry.Modules.Workers.Contracts.WorkerRunFailed;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.WorkerRunPublisherTests;

public sealed partial class PublishAsync : WorkerDispatchServiceTestBase
{
    private const string Branch = "feat/42-add-retry";

    private static readonly CommitSha Head = CommitSha.From("3333333333333333333333333333333333333333");

    private static readonly RunBase Base = new(
        CommitSha.From("1111111111111111111111111111111111111111"),
        RunBranchHead: null);

    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();

    private readonly IssueId _issueId = IssueId.New();

    private readonly CapturingIntegrationEventDispatcher _events = new();

    private readonly RecordingRunPublishingCommands _commands = new();

    private readonly FakeWorkerOrchestrator _orchestrator = new();

    private readonly CapturingSystemNotificationBroadcaster _broadcaster = new();

    [Fact]
    public async Task ARunThatFinishedWithNoPullRequest_GetsOneOpenedByCode()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        _commands.Opened.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            opened => opened.Branch.ShouldBe(Branch),
            opened => opened.Title.ShouldBe("feat: Add retry"),
            opened => opened.Body.ShouldContain("Closes #42"));
    }

    [Fact]
    public async Task ThePush_CarriesTheBaseFromPrepareAndTheAccountIdentity()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new();

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        publisher.PublishRequests.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            request => request.Base.ShouldBe(Base),
            request => request.RunBranch.ShouldBe(BranchName.From(Branch)),
            request => request.Identity.Email.ShouldBe("1+octocat@users.noreply.github.com"));
    }

    [Fact]
    public async Task SettlingThePullRequest_LooksItUpByThePublishedHead()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        StubPostExitProviderQueries provider = new(hasCommits: true);

        // Act
        await RunPublisherAsync(publisher, provider);

        // Assert
        provider.PublishedHeadsLookedUp.ShouldNotBeEmpty();
        provider.PublishedHeadsLookedUp[0].ShouldBe(Head);
    }

    [Fact]
    public async Task ALaterRunOnAnOpenPullRequest_PostsOneSummaryAndOpensNone()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 3, ["fix: b"], [], []));
        StubPostExitProviderQueries provider = new(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, "https://github.com/owner/repo/pull/7"));

        // Act
        await RunPublisherAsync(publisher, provider);

        // Assert
        _commands.ShouldSatisfyAllConditions(
            commands => commands.Opened.ShouldBeEmpty(),
            commands => commands.Summaries.ShouldHaveSingleItem().PullRequestUrl.ShouldBe("https://github.com/owner/repo/pull/7"));
        WorkerRunCompletedEvent completed = _events.Captured.OfType<WorkerRunCompletedEvent>().ShouldHaveSingleItem();
        completed.Publish.ShouldNotBeNull().ShouldSatisfyAllConditions(
            facts => facts.PushedHeadSha.ShouldBe(Head.Value),
            facts => facts.BranchCommitCount.ShouldBe(3),
            facts => facts.PullRequestUrl.ShouldBe("https://github.com/owner/repo/pull/7"));
    }

    [Fact]
    public async Task APublishedRunWithRevertedFiles_CarriesTheirPathsInItsPublishFacts()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(
            Head,
            1,
            ["feat: a"],
            [
                new RevertedFile("assets/font.woff2", RevertedFileReason.Binary, 120),
                new RevertedFile("data/dump.json", RevertedFileReason.Oversized, 9_000_000),
            ],
            []));
        StubPostExitProviderQueries provider = new(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, "https://github.com/owner/repo/pull/7"));

        // Act
        await RunPublisherAsync(publisher, provider);

        // Assert
        _events.Captured.OfType<WorkerRunCompletedEvent>().ShouldHaveSingleItem()
            .Publish.ShouldNotBeNull()
            .RevertedPaths.ShouldBe(["assets/font.woff2", "data/dump.json"]);
    }

    [Fact]
    public async Task AFailedRun_PublishesToTheBranchWithoutOpeningAPullRequest()
    {
        // Arrange
        SeedPublishingRun(new RunExit(1, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["wip"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        _commands.Opened.ShouldBeEmpty();
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<FailedRun>().BranchName.ShouldBe(BranchName.From(Branch));
    }

    [Fact]
    public async Task ARunThatAsked_PublishesToTheBranchWithoutOpeningAPullRequest()
    {
        // Arrange
        SeedAskingPublishingRun(refusesNeedsInput: false);
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["wip"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        _commands.Opened.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARunStartedByContinueWithoutAnswerThatAsked_GetsItsPullRequestOpenedAsIfDone()
    {
        // Arrange
        SeedAskingPublishingRun(refusesNeedsInput: true);
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["feat: add retry"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        _commands.Opened.ShouldHaveSingleItem().Branch.ShouldBe(Branch);
    }

    [Fact]
    public async Task ATransientFailure_WaitsToRetryAndHoldsNoSlot()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Failed("provider down", PublishFailureKind.Transient));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        PublishFailedRun failed = (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<PublishFailedRun>();
        failed.IsExhausted.ShouldBeFalse();
        _events.Captured.OfType<WorkerRunPublishPhaseChanged>().ShouldHaveSingleItem().Phase.ShouldBe(WorkerRunPublishPhase.Retrying);
        (await db.GetSlotOccupancyCountAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task APermanentFailure_SendsTheIssueToNeedsAttentionAndFreesTheSlot()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("invalid: run tip does not descend from the run's base", PublishFailureKind.Permanent));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<PublishFailedRun>().IsExhausted.ShouldBeTrue();
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            failed => failed.Category.ShouldBe(FailureCategory.PublishFailedToken),
            failed => failed.BranchName.ShouldBe(Branch));
        (await db.GetSlotOccupancyCountAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task ARefusedToken_SchedulesTheNextAttemptAfterTheFirstRetryDelay()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("could not reach the repository: fatal: repository 'x' not found", PublishFailureKind.Refused));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        AssertRetryScheduledAfterTheFirstDelay(
            (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<PublishFailedRun>());
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARefusedToken_TellsMonitoringTheRunsRepositoryRefusedAccess()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("could not reach the repository: The requested URL returned error: 403", PublishFailureKind.Refused));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun run = await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        _events.Captured.OfType<WorkerRunAccessRefused>().ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunAccessRefused(run.Id, _repositoryId.Value));
    }

    [Theory]
    [InlineData(PublishFailureKind.Transient)]
    [InlineData(PublishFailureKind.Permanent)]
    [InlineData(PublishFailureKind.Unreachable)]
    [InlineData(PublishFailureKind.Rejected)]
    public async Task AFailureTheProviderDidNotRefuse_DoesNotTellMonitoring(PublishFailureKind kind)
    {
        // Arrange
        SeedDispatchPause();
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("the publish failed", kind));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        _events.Captured.OfType<WorkerRunAccessRefused>().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARejectedToken_SchedulesTheNextAttemptAfterTheFirstRetryDelay()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("could not reach the repository: fatal: Authentication failed for 'x'", PublishFailureKind.Rejected));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        AssertRetryScheduledAfterTheFirstDelay(
            (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<PublishFailedRun>());
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARejectedToken_TellsMonitoringTheRunsTokenWasRejected()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("could not reach the repository: The requested URL returned error: 401", PublishFailureKind.Rejected));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun run = await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        _events.Captured.OfType<WorkerRunTokenRejected>().ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunTokenRejected(run.Id, _repositoryId.Value));
        _events.Captured.OfType<WorkerRunAccessRefused>().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(PublishFailureKind.Transient)]
    [InlineData(PublishFailureKind.Permanent)]
    [InlineData(PublishFailureKind.Unreachable)]
    [InlineData(PublishFailureKind.Refused)]
    public async Task AFailureTheProviderDidNotReject_DoesNotTellMonitoringOfARejection(PublishFailureKind kind)
    {
        // Arrange
        SeedDispatchPause();
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("the publish failed", kind));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        _events.Captured.OfType<WorkerRunTokenRejected>().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(PublishFailureKind.Rejected)]
    [InlineData(PublishFailureKind.Refused)]
    public async Task ARejectedOrRefusedTokenOnEveryAttempt_ExhaustsTheRetriesAndFailsThePublish(PublishFailureKind kind)
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            Enumerable.Range(0, PublishRetryPolicy.MaxAttempts)
                .Select(_ => (PublishResult)new PublishResult.Failed("the provider said no", kind))
                .ToArray());

        // Act
        for (int attempt = 1; attempt < PublishRetryPolicy.MaxAttempts; attempt++)
        {
            await RunPublisherAsync(publisher, new StubPostExitProviderQueries());
            await StartScheduledRetryAsync();
        }

        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        PublishFailedRun failed = (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<PublishFailedRun>();
        failed.ShouldSatisfyAllConditions(
            run => run.IsExhausted.ShouldBeTrue(),
            run => run.FailedPublishAttempts.ShouldBe(PublishRetryPolicy.MaxAttempts));
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldHaveSingleItem()
            .Category.ShouldBe(FailureCategory.PublishFailedToken);
    }

    [Fact]
    public async Task ARefusedPullRequestOpen_SchedulesTheNextAttemptAfterTheFirstRetryDelay()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        RecordingRunPublishingCommands commands = new() { OpenError = RunPublishingErrors.Refused("returned 403.") };

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true), commands: commands);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        AssertRetryScheduledAfterTheFirstDelay(
            (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<PublishFailedRun>());
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARefusedPullRequestOpen_TellsMonitoringTheRunsRepositoryRefusedAccess()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        RecordingRunPublishingCommands commands = new() { OpenError = RunPublishingErrors.Refused("returned 404.") };

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true), commands: commands);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun run = await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        _events.Captured.OfType<WorkerRunAccessRefused>().ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunAccessRefused(run.Id, _repositoryId.Value));
    }

    [Theory]
    [InlineData(RunPublishingErrors.TransientCode)]
    [InlineData(RunPublishingErrors.PermanentCode)]
    public async Task APullRequestOpenTheProviderDidNotRefuse_DoesNotTellMonitoring(string code)
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        RecordingRunPublishingCommands commands = new() { OpenError = new Error(code, "returned 422.") };

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true), commands: commands);

        // Assert
        _events.Captured.OfType<WorkerRunAccessRefused>().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARetryAfterARefusedPullRequestOpen_OpensThePullRequestWithoutPushingAgain()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        StubPostExitProviderQueries provider = new(hasCommits: true);
        await RunPublisherAsync(
            publisher,
            provider,
            commands: new RecordingRunPublishingCommands { OpenError = RunPublishingErrors.Refused("returned 403.") });
        await StartScheduledRetryAsync();
        RecordingRunPublishingCommands commands = new();

        // Act
        await RunPublisherAsync(publisher, provider, commands: commands);

        // Assert
        publisher.PublishRequests.ShouldHaveSingleItem();
        commands.Opened.ShouldHaveSingleItem().Branch.ShouldBe(Branch);
    }

    [Fact]
    public async Task ADivergedBranch_CompletesWithTheSideBranchAndOpensNoPullRequest()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Diverged(
            BranchName.From(Branch),
            BranchName.From($"{Branch}-run-1"),
            Head,
            BranchDivergenceReason.BranchMoved,
            [],
            []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        _commands.Opened.ShouldBeEmpty();
        _events.Captured.OfType<WorkerRunCompletedEvent>().ShouldHaveSingleItem()
            .Publish.ShouldNotBeNull().DivergedSideBranch.ShouldBe($"{Branch}-run-1");
    }

    // ADR 0101: a refused force push is a divergence, never a failed publish: a retry would hit the same refusal.
    [Fact]
    public async Task ARefusedForcePush_CompletesWithTheSideBranchAndItsReason()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Diverged(
            BranchName.From(Branch),
            BranchName.From($"{Branch}-run-1"),
            Head,
            BranchDivergenceReason.ForcePushProtected,
            [],
            []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun run = await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        RunPublishFacts facts = _events.Captured.OfType<WorkerRunCompletedEvent>().ShouldHaveSingleItem().Publish.ShouldNotBeNull();
        facts.ShouldSatisfyAllConditions(
            () => facts.DivergedSideBranch.ShouldBe($"{Branch}-run-1"),
            () => facts.DivergenceReason.ShouldBe(BranchDivergenceReason.ForcePushProtected),
            () => run.Divergence.ShouldBe(
                new BranchDivergence(BranchName.From($"{Branch}-run-1"), BranchDivergenceReason.ForcePushProtected)));
    }

    [Fact]
    public async Task ADetectedSecret_BlocksThePublishKeepsTheHandOffVolumeAndOpensNoPullRequest()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        SecretFinding finding = new("src/appsettings.json", 14, Head, "aws-access-token");
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.SecretDetected([finding]));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        PublishBlockedRun blocked = (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<PublishBlockedRun>();
        blocked.SecretFindings.ShouldBe([finding]);
        _commands.Opened.ShouldBeEmpty();
        _orchestrator.DeletedHandOffVolumes.ShouldBeEmpty();
        _events.Captured.OfType<WorkerRunPublishBlocked>().ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            published => published.FindingCount.ShouldBe(1),
            published => published.BranchName.ShouldBe(Branch));
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldBeEmpty();
        (await db.GetSlotOccupancyCountAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task FilesTheDiffGateReverted_AreListedInTheOpenedPullRequestAndKeptOnTheTerminalRun()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        RevertedFile reverted = new("assets/demo.mp4", RevertedFileReason.Oversized, 50_540_134);
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 3, ["feat: add retry"], [reverted], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        _commands.Opened.ShouldHaveSingleItem().Body.ShouldContain("- `assets/demo.mp4`: too large (48.2 MB)");
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .RevertedFiles.ShouldBe([reverted]);
    }

    [Fact]
    public async Task FilesTheDiffGateReverted_AreListedInTheSummaryCommentOfALaterRun()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(
            Head,
            3,
            ["fix: b"],
            [new RevertedFile("tools/protoc.exe", RevertedFileReason.Binary, 3_250_585)],
            []));
        StubPostExitProviderQueries provider = new(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, "https://github.com/owner/repo/pull/7"));

        // Act
        await RunPublisherAsync(publisher, provider);

        // Assert
        _commands.Summaries.ShouldHaveSingleItem().Body.ShouldContain("<details><summary>Reverted files (1)</summary>");
    }

    [Fact]
    public async Task GenericFindings_AreListedInTheOpenedPullRequestAndKeptOnTheTerminalRun()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        SecretFinding generic = new("src/store.ts", 3, Head, "generic-api-key");
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 3, ["feat: add retry"], [], [generic]));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        _commands.Opened.ShouldHaveSingleItem().Body
            .ShouldContain("> - 1 line matched a generic secret pattern; check it is not a real secret.");
        _commands.Opened.Single().Body.ShouldContain("- `src/store.ts` line 3: rule `generic-api-key`");
        await using FoundryDbContext db = CreateDbContext();
        WorkerRun run = await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken);
        run.ShouldSatisfyAllConditions(
            () => run.GenericFindings.ShouldBe([generic]),
            () => run.ConfirmedFindings.ShouldBeEmpty());
    }

    [Fact]
    public async Task GenericFindings_AreListedInTheSummaryCommentOfALaterRun()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(
            Head,
            3,
            ["fix: b"],
            [],
            [new SecretFinding("docs/README.md", 12, Head, "generic-api-key")]));
        StubPostExitProviderQueries provider = new(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, "https://github.com/owner/repo/pull/7"));

        // Act
        await RunPublisherAsync(publisher, provider);

        // Assert
        _commands.Summaries.ShouldHaveSingleItem().Body.ShouldContain("- `docs/README.md` line 12: rule `generic-api-key`");
    }

    [Fact]
    public async Task AnUnreachableProvider_PausesTheRunsHostAndWaitsToRetry()
    {
        // Arrange
        SeedDispatchPause();
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("could not reach the repository: Could not resolve host", PublishFailureKind.Unreachable));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<PublishFailedRun>().IsExhausted.ShouldBeFalse();
        DispatchPause settings = await db.Set<DispatchPause>().SingleAsync(TestContext.Current.CancellationToken);
        settings.HostPauses.ShouldHaveSingleItem().Host.ShouldBe("github.com");
        _broadcaster.SentNotifications.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            notification => notification.Category.ShouldBe("dispatch"),
            notification => notification.IsActive.ShouldBeTrue());
    }

    [Fact]
    public async Task AnUnreachableProvider_StoresAnOpenHostIntervalWithTheFailedPublish()
    {
        // Arrange
        SeedDispatchPause();
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("could not reach the repository: Could not resolve host", PublishFailureKind.Unreachable));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<PublishFailedRun>();
        DispatchPauseInterval interval = await db.Set<DispatchPauseInterval>().SingleAsync(TestContext.Current.CancellationToken);
        interval.ShouldSatisfyAllConditions(
            () => interval.Reason.ShouldBe(DispatchPauseReason.Host),
            () => interval.Host.ShouldBe("github.com"),
            () => interval.EndedAt.ShouldBeNull());
    }

    [Fact]
    public async Task AnUnreachableProvider_OnAnAlreadyPausedHost_LeavesThePauseAsItWas()
    {
        // Arrange
        DateTimeOffset pausedAt = DateTimeOffset.UtcNow.AddMinutes(-10);
        SeedDispatchPause(settings =>
        {
            settings.PauseHost("github.com", pausedAt);
            settings.RecordProbeUnreachable("github.com", pausedAt.AddMinutes(1));
        });
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("could not reach the repository", PublishFailureKind.Unreachable));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        DispatchPause settings = await db.Set<DispatchPause>().SingleAsync(TestContext.Current.CancellationToken);
        settings.HostPauses.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            pause => pause.PausedAt.ShouldBe(pausedAt),
            pause => pause.ProbeAttempts.ShouldBe(1));
        _broadcaster.SentNotifications.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(PublishFailureKind.Transient)]
    [InlineData(PublishFailureKind.Permanent)]
    [InlineData(PublishFailureKind.Refused)]
    [InlineData(PublishFailureKind.Rejected)]
    public async Task AFailureThatReachedTheProvider_DoesNotPauseTheHost(PublishFailureKind kind)
    {
        // Arrange
        SeedDispatchPause();
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Failed("the remote branch moved during publish", kind));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<DispatchPause>().SingleAsync(TestContext.Current.CancellationToken)).HostPauses.ShouldBeEmpty();
        _broadcaster.SentNotifications.ShouldBeEmpty();
    }

    private void SeedDispatchPause(Action<DispatchPause>? configure = null)
    {
        using FoundryDbContext db = CreateDbContext();
        DispatchPause settings = DispatchPause.Create();
        configure?.Invoke(settings);
        db.Set<DispatchPause>().Add(settings);
        db.SaveChanges();
    }

    [Fact]
    public async Task AConfirmedRun_PassesItsConfirmedFindingsToThePush()
    {
        // Arrange
        SecretFinding finding = new("src/store.ts", 3, Head, "generic-api-key");
        SeedConfirmedPublishingRun(finding);
        FakePublisher publisher = new();

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries());

        // Assert
        publisher.PublishRequests.ShouldHaveSingleItem().ConfirmedFindings.ShouldBe([finding]);
    }

    [Fact]
    public async Task AConfirmedRun_ListsItsConfirmedFindingsInTheOpenedPullRequest()
    {
        // Arrange
        SeedConfirmedPublishingRun(new SecretFinding("src/store.ts", 3, Head, "generic-api-key"));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        _commands.Opened.ShouldHaveSingleItem().Body.ShouldContain("- `src/store.ts` line 3: rule `generic-api-key`");
    }

    [Fact]
    public async Task AConfirmedRevision_ListsItsConfirmedFindingsInTheSummaryComment()
    {
        // Arrange
        SeedConfirmedPublishingRun(new SecretFinding("src/store.ts", 3, Head, "generic-api-key"));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 3, ["fix: b"], [], []));
        StubPostExitProviderQueries provider = new(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, "https://github.com/owner/repo/pull/7"));

        // Act
        await RunPublisherAsync(publisher, provider);

        // Assert
        _commands.Summaries.ShouldHaveSingleItem().Body.ShouldContain("<details><summary>Confirmed false positives (1)</summary>");
    }

    [Fact]
    public async Task TheSummaryCommentOfALaterRun_IsHeadedWithTheIssuesRunKindAndLaysOutTheDescription()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 3, ["fix: b"], [], []));
        StubPostExitProviderQueries provider = new(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, "https://github.com/owner/repo/pull/7"));

        // Act
        await RunPublisherAsync(publisher, provider, IssueSummary.ChecksFixRunKind);

        // Assert
        _commands.Summaries.ShouldHaveSingleItem().Body
            .ShouldBe("### Checks fix\n\n**Changes**\n- Adds retry with backoff.\n\n**Verified**\n- dotnet test: passed.");
    }

    [Fact]
    public async Task WhenTheIssueReportsNoRunKind_TheSummaryCommentHasNoHeading()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 3, ["fix: b"], [], []));
        StubPostExitProviderQueries provider = new(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, "https://github.com/owner/repo/pull/7"));

        // Act
        await RunPublisherAsync(publisher, provider, issueRunKind: null);

        // Assert
        _commands.Summaries.ShouldHaveSingleItem().Body.ShouldStartWith("**Changes**\n");
    }

    [Fact]
    public async Task AConfirmedRunThatFindsOtherFindings_IsBlockedAgainOnTheNewFindings()
    {
        // Arrange
        SecretFinding confirmed = new("src/store.ts", 3, Head, "generic-api-key");
        SecretFinding other = new("src/other.ts", 9, Head, "generic-api-key");
        SeedConfirmedPublishingRun(confirmed);
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.SecretDetected([other]));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        PublishBlockedRun blocked = (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<PublishBlockedRun>();
        blocked.ShouldSatisfyAllConditions(
            () => blocked.SecretFindings.ShouldBe([other]),
            () => blocked.ConfirmedFindings.ShouldBe([confirmed]));
    }

    private void SeedPublishingRun(RunExit exit)
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(_issueId, WorkerRunId.New());
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        ActiveRun active = starting.Activate(ContainerId.From("container-1"), BranchName.From(Branch), _repositoryId);
        PublishingRun publishing = active.BeginPublishing(
            exit,
            containerOutput: null,
            exit.FinishedCleanly ? RunVerdict.Done([]) : null,
            new RunPullRequestText("Add retry", new RunPullRequestDescription(null, ["Adds retry with backoff."], ["dotnet test: passed."], [], null)));
        db.Set<WorkerRun>().Add(publishing);
        db.SaveChanges();
    }

    private static void AssertRetryScheduledAfterTheFirstDelay(PublishFailedRun failed) =>
        failed.ShouldSatisfyAllConditions(
            run => run.FailedPublishAttempts.ShouldBe(1),
            run => run.NextPublishAttemptAt.ShouldBe(run.PublishFailedAt + PublishRetryPolicy.RetryDelays[0]));

    private void SeedAskingPublishingRun(bool refusesNeedsInput)
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), refusesNeedsInput: refusesNeedsInput);
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        ActiveRun active = starting.Activate(ContainerId.From("container-1"), BranchName.From(Branch), MonitoredRepositoryId.New());
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
            containerOutput: null,
            RunVerdict.NeedsInput([StructuredQuestionBuilder.Build(question: "Which database?")], []),
            new RunPullRequestText("Add retry", new RunPullRequestDescription(null, ["Adds retry with backoff."], ["dotnet test: passed."], [], null)));
        db.Set<WorkerRun>().Add(publishing);
        db.SaveChanges();
    }

    private void SeedConfirmedPublishingRun(SecretFinding finding)
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New());
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        ActiveRun active = starting.Activate(ContainerId.From("container-1"), BranchName.From(Branch), MonitoredRepositoryId.New());
        RunExit exit = new(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow);
        PublishingRun confirmed = active
            .BeginPublishing(exit, containerOutput: null, RunVerdict.Done([]), new RunPullRequestText("Add retry", new RunPullRequestDescription(null, ["Adds retry."], ["dotnet test: passed."], [], null)))
            .BlockPublish([finding], DateTimeOffset.UtcNow)
            .ConfirmFalsePositives(DateTimeOffset.UtcNow);
        db.Set<WorkerRun>().Add(confirmed);
        db.SaveChanges();
    }

    private async Task RunPublisherAsync(
        FakePublisher publisher,
        StubPostExitProviderQueries provider,
        string? issueRunKind = IssueSummary.FreshRunKind,
        RecordingRunPublishingCommands? commands = null,
        IIssueContentQueries? contentQueries = null,
        ILogger<WorkerRunPublisher>? logger = null)
    {
        await using FoundryDbContext db = CreateDbContext();
        DomainEventDispatcher domainEvents = new(new ServiceCollection().BuildServiceProvider());
        NullContainerOutputParser parser = new();
        WorkerRunPublisher sut = new(
            db,
            publisher,
            StubRepositoryDispatchQueries.WithToken("ghp_test"),
            commands ?? _commands,
            provider,
            contentQueries ?? new StubIssueContentQueries(),
            new StubIssueQueries(runKind: issueRunKind),
            new StubGlobalSettingsQueries(),
            parser,
            new WorkerOutcomeResolver(provider, parser, [new TriageOutcomeResolver(parser)], prRetryDelay: TimeSpan.Zero),
            new WorkerOutcomeApplier(
                db,
                new FakeWorkerOrchestrator(),
                _events,
                new NullIntegrationEventProcessor(),
                domainEvents,
                _broadcaster,
                TimeProvider.System,
                NullLogger<WorkerOutcomeApplier>.Instance),
            _orchestrator,
            _events,
            domainEvents,
            _broadcaster,
            TimeProvider.System,
            logger ?? NullLogger<WorkerRunPublisher>.Instance);

        PublishingRun run = await db.Set<PublishingRun>().SingleAsync(TestContext.Current.CancellationToken);
        await sut.PublishAsync(run, TestContext.Current.CancellationToken);
    }
}
