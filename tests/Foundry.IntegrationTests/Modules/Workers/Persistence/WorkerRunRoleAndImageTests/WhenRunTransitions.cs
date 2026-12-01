using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Persistence.WorkerRunRoleAndImageTests;

public sealed class WhenRunTransitions : IAsyncDisposable
{
    private const string Commit = "4012a6df0123456789abcdef0123456789abcdef";

    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task TheRoleAndImageRecordedAtStartArePersistedOnTheTerminalRun()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();
        StartingRun starting = StartingRun.Begin(IssueId.New(), runId, WorkerRole.Implement, "foundry-worker:local@sha256:abc");
        ActiveRun active = starting.Activate(
            ContainerId.From("container-role-image"),
            BranchName.From("feat/42-test"),
            MonitoredRepositoryId.New());
        CompletedRun completed = active.Complete(0, BranchName.From("feat/42-test"), pullRequestUrl: null);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            dbContext.Set<WorkerRun>().Add(completed);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        WorkerRun persisted;
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            persisted = await dbContext.Set<WorkerRun>()
                .SingleAsync(run => run.Id == runId, TestContext.Current.CancellationToken);
        }

        // Assert
        persisted.ShouldSatisfyAllConditions(
            () => persisted.ShouldBeOfType<CompletedRun>(),
            () => persisted.Role.ShouldBe(WorkerRole.Implement),
            () => persisted.Image.ShouldBe("foundry-worker:local@sha256:abc"));
    }

    [Fact]
    public async Task TheKindAndCommitRecordedAtClaimArePersistedOnTheCompletedRun()
    {
        // Arrange
        ClaimedIssueDispatch claim = Claim(new DispatchContext.Fresh("feat/44-test"));
        CompletedRun completed = StartingRun.Begin(claim.IssueId, claim.WorkerRunId, claim: claim, foundryCommit: Commit)
            .Activate(ContainerId.From("container-kind"), BranchName.From("feat/44-test"), MonitoredRepositoryId.New())
            .Complete(0, BranchName.From("feat/44-test"), pullRequestUrl: null);

        // Act
        WorkerRun persisted = await RoundTripAsync(completed);

        // Assert
        persisted.ShouldSatisfyAllConditions(
            () => persisted.ShouldBeOfType<CompletedRun>(),
            () => persisted.Kind.ShouldBe(DispatchContextKind.Fresh),
            () => persisted.FoundryCommit.ShouldBe(Commit));
    }

    [Fact]
    public async Task TheKindAndCommitRecordedAtClaimArePersistedOnARunThatFailedBeforeActivation()
    {
        // Arrange
        ClaimedIssueDispatch claim = Claim(new DispatchContext.Triage());
        FailedRun failed = StartingRun.Begin(claim.IssueId, claim.WorkerRunId, claim: claim, foundryCommit: Commit)
            .Fail(new FailureReason.ContainerError("docker unreachable"));

        // Act
        WorkerRun persisted = await RoundTripAsync(failed);

        // Assert
        persisted.ShouldSatisfyAllConditions(
            () => persisted.ShouldBeOfType<FailedRun>(),
            () => persisted.Kind.ShouldBe(DispatchContextKind.Triage),
            () => persisted.FoundryCommit.ShouldBe(Commit));
    }

    private static ClaimedIssueDispatch Claim(DispatchContext context) =>
        new(
            IssueId.New(),
            WorkerRunId.New(),
            44,
            "Test Issue",
            "owner/repo",
            new Uri("https://github.com/owner/repo.git"),
            BranchName.From("feat/44-test"),
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            context,
            "https://api.github.com/repos/owner/repo/issues/44");

    private async Task<WorkerRun> RoundTripAsync(WorkerRun run)
    {
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            dbContext.Set<WorkerRun>().Add(run);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            return await dbContext.Set<WorkerRun>()
                .SingleAsync(persisted => persisted.Id == run.Id, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ANeedsInputVerdictIsPersistedWithItsQuestionsOnTheTerminalRun()
    {
        // Arrange
        WorkerRunId runId = WorkerRunId.New();
        RunVerdict verdict = RunVerdict.NeedsInput(
        [
            StructuredQuestionBuilder.Build(question: "Which database?"),
            StructuredQuestionBuilder.Build(question: "Keep the v1 endpoint?"),
        ], []);
        ActiveRun active = StartingRun.Begin(IssueId.New(), runId, WorkerRole.Implement, image: null).Activate(
            ContainerId.From("container-verdict"),
            BranchName.From("feat/43-test"),
            MonitoredRepositoryId.New());
        CompletedRun completed = active.Complete(0, BranchName.From("feat/43-test"), pullRequestUrl: null, verdict: verdict);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            dbContext.Set<WorkerRun>().Add(completed);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        WorkerRun persisted;
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            persisted = await dbContext.Set<WorkerRun>()
                .SingleAsync(run => run.Id == runId, TestContext.Current.CancellationToken);
        }

        // Assert
        persisted.ShouldSatisfyAllConditions(
            () => persisted.VerdictStatus.ShouldBe(RunVerdictStatus.NeedsInput),
            () => persisted.Verdict.ShouldBe(verdict));
    }
}
