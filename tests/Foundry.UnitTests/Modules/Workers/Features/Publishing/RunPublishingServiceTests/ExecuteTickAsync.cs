using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerDispatchServiceTests;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.RunPublishingServiceTests;

/// <summary>
/// The publishing loop holds every publish whose repository cannot publish (its provider host paused, or a Publish Hold
/// Monitoring reports) until the hold clears, so neither spends a run's publish attempts.
/// <see cref="StubRepositoryDispatchQueries.WithToken"/> puts every run on <c>github.com</c>.
/// </summary>
public sealed class ExecuteTickAsync : WorkerDispatchServiceTestBase
{
    private const string Branch = "feat/42-add-retry";

    private static readonly RunBase Base = new(
        CommitSha.From("1111111111111111111111111111111111111111"),
        RunBranchHead: null);

    private static readonly PausedHost GitHubPaused = new(
        "github.com",
        DateTimeOffset.UtcNow.AddMinutes(-30),
        ProbeAttempts: 3,
        NextProbeAt: DateTimeOffset.UtcNow.AddMinutes(5));

    private readonly FakePublisher _publisher = new();
    private readonly StubRepositoryDispatchQueries _repositoryDispatchQueries = StubRepositoryDispatchQueries.WithToken("ghp_test");
    private readonly CapturingIntegrationEventDispatcher _events = new();

    [Fact]
    public async Task ADuePublishRetry_OnAPausedHost_IsNotRunAndKeepsItsAttempts()
    {
        // Arrange
        PublishFailedRun seeded = SeedPublishFailedRun(failedAt: DateTimeOffset.UtcNow.AddMinutes(-5));

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused));

        // Assert
        _publisher.PublishRequests.ShouldBeEmpty();
        await using FoundryDbContext db = CreateDbContext();
        PublishFailedRun run = (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<PublishFailedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.FailedPublishAttempts.ShouldBe(1),
            () => run.NextPublishAttemptAt.ShouldBe(seeded.NextPublishAttemptAt),
            () => run.PublishHeldBy.ShouldBe(PublishHeldBy.HostPaused));
    }

    [Fact]
    public async Task ADuePublishRetry_RunsOnTheFirstTickAfterThePauseClears()
    {
        // Arrange
        SeedPublishFailedRun(failedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused));

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _publisher.PublishRequests.ShouldHaveSingleItem();
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldNotBeOfType<PublishFailedRun>();
    }

    [Fact]
    public async Task AFirstPublish_OnAPausedHost_IsHeldByThePause()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused));

        // Assert
        _publisher.PublishRequests.ShouldBeEmpty();
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<PublishFailedRun>().PublishHeldBy.ShouldBe(PublishHeldBy.HostPaused);
    }

    [Fact]
    public async Task AFirstPublish_PublishesOnTheFirstTickAfterThePauseClears()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused));

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _publisher.PublishRequests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ARunPastItsHandOffTimeToLive_OnAPausedHost_IsDiscarded()
    {
        // Arrange
        DateTimeOffset exitedAt = DateTimeOffset.UtcNow - PublishRetryPolicy.HandOffTimeToLive - TimeSpan.FromMinutes(5);
        SeedPublishFailedRun(failedAt: exitedAt.AddMinutes(1), exitedAt);

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused));

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken))
            .ShouldBeOfType<FailedRun>().Reason.ShouldBeOfType<FailureReason.PublishExpired>();
        _publisher.PublishRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARunOnAnotherHost_PublishesWhileADifferentHostIsPaused()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);
        SeedPublishFailedRun(failedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        PausedHost gitLabPaused = GitHubPaused with { Host = "gitlab.com" };

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries(gitLabPaused));

        // Assert
        _publisher.PublishRequests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task APausedHost_IsMatchedRegardlessOfCase()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused with { Host = "GitHub.com" }));

        // Assert
        _publisher.PublishRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ADuePublishRetry_WhoseTokenIsUnusable_IsHeldAndKeepsItsAttempts()
    {
        // Arrange
        PublishFailedRun seeded = SeedPublishFailedRun(failedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _publisher.PublishRequests.ShouldBeEmpty();
        PublishFailedRun run = await SingleRunAsync<PublishFailedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.FailedPublishAttempts.ShouldBe(1),
            () => run.NextPublishAttemptAt.ShouldBe(seeded.NextPublishAttemptAt),
            () => run.PublishHeldBy.ShouldBe(PublishHeldBy.TokenUnusable));
    }

    [Theory]
    [InlineData(PublishHold.TokenUnusable, PublishHeldBy.TokenUnusable)]
    [InlineData(PublishHold.WriteAccessRefused, PublishHeldBy.WriteAccessRefused)]
    [InlineData(PublishHold.WriteAccessDenied, PublishHeldBy.WriteAccessDenied)]
    public async Task AFirstPublish_WhoseRepositoryCannotPublish_IsHeldWithoutSpendingAnAttempt(
        PublishHold hold,
        PublishHeldBy expected)
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);
        _repositoryDispatchQueries.Hold = hold;

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _publisher.PublishRequests.ShouldBeEmpty();
        PublishFailedRun run = await SingleRunAsync<PublishFailedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.FailedPublishAttempts.ShouldBe(0),
            () => run.IsExhausted.ShouldBeFalse(),
            () => run.PublishHeldBy.ShouldBe(expected),
            () => run.PublishFailureReason.ShouldStartWith("Held before publishing: "));
    }

    [Fact]
    public async Task AFirstPublish_ThatIsHeld_ShowsAsHeld()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _events.Captured.OfType<WorkerRunPublishPhaseChanged>().ShouldHaveSingleItem()
            .Phase.ShouldBe(WorkerRunPublishPhase.Held);
    }

    [Fact]
    public async Task ADuePublishRetry_HeldOverSeveralTicks_ShowsAsHeldOnce()
    {
        // Arrange
        SeedPublishFailedRun(failedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _events.Captured.OfType<WorkerRunPublishPhaseChanged>().ShouldHaveSingleItem()
            .Phase.ShouldBe(WorkerRunPublishPhase.Held);
    }

    [Fact]
    public async Task AHeldPublish_WhoseCauseChanges_ShowsAsHeldAgain()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused));

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _events.Captured.OfType<WorkerRunPublishPhaseChanged>().Select(changed => changed.Phase)
            .ShouldBe([WorkerRunPublishPhase.Held, WorkerRunPublishPhase.Held]);
    }

    [Fact]
    public async Task AHeldPublish_WhenTheHoldClears_ShowsAsPublishing()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;
        await TickAsync(new PausedHostsDispatchPauseQueries());
        _repositoryDispatchQueries.Hold = PublishHold.None;

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _events.Captured.OfType<WorkerRunPublishPhaseChanged>().Select(changed => changed.Phase)
            .ShouldBe([WorkerRunPublishPhase.Held, WorkerRunPublishPhase.Publishing]);
    }

    [Fact]
    public async Task AHeldPublish_IsReleasedOnTheFirstTickAfterTheHoldClears()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;
        await TickAsync(new PausedHostsDispatchPauseQueries());
        _repositoryDispatchQueries.Hold = PublishHold.None;

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        _publisher.PublishRequests.ShouldHaveSingleItem();
        await using FoundryDbContext db = CreateDbContext();
        (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldNotBeOfType<PublishFailedRun>();
    }

    [Fact]
    public async Task AHeldPublish_WhoseCauseChanges_StoresTheNewCause()
    {
        // Arrange
        SeedPublishingRun(DateTimeOffset.UtcNow);
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused));

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        (await SingleRunAsync<PublishFailedRun>()).PublishHeldBy.ShouldBe(PublishHeldBy.TokenUnusable);
    }

    [Fact]
    public async Task AHeldRunPastItsHandOffTimeToLive_IsDiscarded()
    {
        // Arrange
        DateTimeOffset exitedAt = DateTimeOffset.UtcNow - PublishRetryPolicy.HandOffTimeToLive - TimeSpan.FromMinutes(5);
        SeedHeldRun(PublishHeldBy.TokenUnusable, heldAt: exitedAt.AddMinutes(1), exitedAt);
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries());

        // Assert
        (await SingleRunAsync<FailedRun>()).Reason.ShouldBeOfType<FailureReason.PublishExpired>();
    }

    [Fact]
    public async Task AnExhaustedPublish_IsNeverHeld()
    {
        // Arrange
        SeedExhaustedRun(failedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        _repositoryDispatchQueries.Hold = PublishHold.TokenUnusable;

        // Act
        await TickAsync(new PausedHostsDispatchPauseQueries(GitHubPaused));

        // Assert
        PublishFailedRun run = await SingleRunAsync<PublishFailedRun>();
        run.ShouldSatisfyAllConditions(
            () => run.IsExhausted.ShouldBeTrue(),
            () => run.PublishHeldBy.ShouldBeNull());
    }

    private async Task TickAsync(IDispatchPauseQueries dispatchPauseQueries)
    {
        DispatchAndPublishTicker ticker = BuildService(
            new FakeWorkerOrchestrator(),
            dispatchPauseQueries: dispatchPauseQueries,
            publisher: _publisher,
            integrationEventDispatcher: _events,
            repositoryDispatchQueries: _repositoryDispatchQueries);
        await ticker.Publishing.ExecuteTickAsync(TestContext.Current.CancellationToken);
    }

    private static PublishingRun BeginPublishing(DateTimeOffset exitedAt)
    {
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New());
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        ActiveRun active = starting.Activate(ContainerId.From("container-1"), BranchName.From(Branch), MonitoredRepositoryId.New());
        return active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, exitedAt),
            containerOutput: null,
            RunVerdict.Done([]),
            new RunPullRequestText("Add retry", new RunPullRequestDescription(null, ["Adds retry with backoff."], ["dotnet test: passed."], [], null)));
    }

    private void SeedPublishingRun(DateTimeOffset exitedAt)
    {
        using FoundryDbContext db = CreateDbContext();
        db.Set<WorkerRun>().Add(BeginPublishing(exitedAt));
        db.SaveChanges();
    }

    private PublishFailedRun SeedPublishFailedRun(DateTimeOffset failedAt, DateTimeOffset? exitedAt = null)
    {
        using FoundryDbContext db = CreateDbContext();
        PublishFailedRun failed = BeginPublishing(exitedAt ?? failedAt)
            .FailPublish("could not reach the repository", transient: true, failedAt);
        db.Set<WorkerRun>().Add(failed);
        db.SaveChanges();
        return failed;
    }

    private void SeedHeldRun(PublishHeldBy cause, DateTimeOffset heldAt, DateTimeOffset exitedAt)
    {
        using FoundryDbContext db = CreateDbContext();
        db.Set<WorkerRun>().Add(BeginPublishing(exitedAt).Hold(cause, heldAt));
        db.SaveChanges();
    }

    private void SeedExhaustedRun(DateTimeOffset failedAt)
    {
        using FoundryDbContext db = CreateDbContext();
        db.Set<WorkerRun>().Add(BeginPublishing(failedAt).FailPublish("refused", transient: false, failedAt));
        db.SaveChanges();
    }

    private async Task<TRun> SingleRunAsync<TRun>()
        where TRun : WorkerRun
    {
        await using FoundryDbContext db = CreateDbContext();
        return (await db.Set<WorkerRun>().SingleAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<TRun>();
    }
}
