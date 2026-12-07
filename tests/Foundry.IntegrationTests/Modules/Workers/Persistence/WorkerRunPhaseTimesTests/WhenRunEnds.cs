using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Persistence.WorkerRunPhaseTimesTests;

public sealed class WhenRunEnds : IAsyncDisposable
{
    private static readonly DateTimeOffset AttemptedAt = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExitedAt = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PublishedAt = new(2026, 12, 7, 9, 31, 0, TimeSpan.Zero);
    private static readonly BranchName Branch = BranchName.From("feat/44-test");

    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ACompletedRunKeepsItsPhaseTimesAndDurationsThroughEveryStoredState()
    {
        // Arrange
        ClaimedIssueDispatch claim = Claim();
        StartingRun starting = StartingRun.Begin(claim.IssueId, claim.WorkerRunId, claim: claim);
        starting.BeginStartAttempt(AttemptedAt);
        starting.RecordPrepareDuration(TimeSpan.FromMilliseconds(1500));
        starting.RecordDependencyScanDuration(TimeSpan.FromMilliseconds(2500));
        WorkerRun stored = await SaveAsync(starting);
        ActiveRun active = await TransitionAsync(stored, run => ((StartingRun)run).Activate(ContainerId.From("c-1"), Branch, claim.MonitoredRepositoryId));
        PublishingRun publishing = await TransitionAsync(active, run => ((ActiveRun)run).BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, ExitedAt), "log", RunVerdict.Done([]), null));

        // Act
        CompletedRun completed = await TransitionAsync(publishing, run =>
        {
            PublishingRun loaded = (PublishingRun)run;
            loaded.RecordPublished(new PublishResult.NothingToPublish(), PublishedAt);
            return loaded.Complete(0, Branch, pullRequestUrl: null);
        });

        // Assert
        completed.ShouldSatisfyAllConditions(
            () => completed.StartAttemptedAt.ShouldBe(AttemptedAt),
            () => completed.StartedAt.ShouldBe(active.StartedAt),
            () => completed.ExitedAt.ShouldBe(ExitedAt),
            () => completed.PublishedAt.ShouldBe(PublishedAt),
            () => completed.PrepareMs.ShouldBe(1500),
            () => completed.DependencyScanMs.ShouldBe(2500));
    }

    [Fact]
    public async Task AFailedRunWithNoBranchKeepsItsExitAsItsFailureTime()
    {
        // Arrange
        ClaimedIssueDispatch claim = Claim();
        StartingRun starting = StartingRun.Begin(claim.IssueId, claim.WorkerRunId, WorkerRole.Triage, claim: claim);
        starting.BeginStartAttempt(AttemptedAt);
        ActiveRun active = await TransitionAsync(await SaveAsync(starting), run => ((StartingRun)run).Activate(ContainerId.From("c-2"), null, claim.MonitoredRepositoryId));

        // Act
        FailedRun failed = await TransitionAsync(active, run => ((ActiveRun)run).Fail(new FailureReason.Cancelled(), null));

        // Assert
        failed.ShouldSatisfyAllConditions(
            () => failed.StartAttemptedAt.ShouldBe(AttemptedAt),
            () => failed.StartedAt.ShouldBe(active.StartedAt),
            () => failed.ExitedAt.ShouldBe(failed.FailedAt),
            () => failed.PublishedAt.ShouldBeNull(),
            () => failed.PrepareMs.ShouldBeNull());
    }

    private async Task<WorkerRun> SaveAsync(WorkerRun run)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        dbContext.Set<WorkerRun>().Add(run);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return run;
    }

    private async Task<TNext> TransitionAsync<TNext>(WorkerRun current, Func<WorkerRun, TNext> transition)
        where TNext : WorkerRun
    {
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            WorkerRun loaded = await dbContext.Set<WorkerRun>()
                .SingleAsync(run => run.Id == current.Id, TestContext.Current.CancellationToken);
            TNext next = transition(loaded);
            dbContext.Remove(loaded);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
            dbContext.Add(next);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            WorkerRun persisted = await dbContext.Set<WorkerRun>().AsNoTracking()
                .SingleAsync(run => run.Id == current.Id, TestContext.Current.CancellationToken);
            return persisted.ShouldBeOfType<TNext>();
        }
    }

    private static ClaimedIssueDispatch Claim() =>
        new(
            IssueId.New(),
            WorkerRunId.New(),
            44,
            "Test Issue",
            "owner/repo",
            new Uri("https://github.com/owner/repo.git"),
            Branch,
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            new DispatchContext.Triage(),
            "https://api.github.com/repos/owner/repo/issues/44");
}
