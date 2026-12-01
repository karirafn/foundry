using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.Entities.States.StartingRunTests;

public sealed class RecordsKindAndCommit
{
    private const string Commit = "4012a6df0123456789abcdef0123456789abcdef";

    private static ClaimedIssueDispatch Claim(DispatchContext context) =>
        new(
            IssueId.New(),
            WorkerRunId.New(),
            42,
            "Test Issue",
            "owner/repo",
            new Uri("https://github.com/owner/repo.git"),
            BranchName.From("feat/42-test-issue"),
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            context,
            "https://api.github.com/repos/owner/repo/issues/42");

    private static StartingRun Begin(DispatchContext context, string? foundryCommit = Commit)
    {
        ClaimedIssueDispatch claim = Claim(context);
        return StartingRun.Begin(claim.IssueId, claim.WorkerRunId, claim: claim, foundryCommit: foundryCommit);
    }

    [Fact]
    public void WhenBegunFromAClaim_RecordsTheKindOfItsDispatchContext()
    {
        // Act
        StartingRun starting = Begin(new DispatchContext.Continuation("feat/42-test-issue"));

        // Assert
        starting.Kind.ShouldBe(DispatchContextKind.Continuation);
    }

    [Fact]
    public void WhenBegunWithoutAClaim_TheKindIsUnknown()
    {
        // Act
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), foundryCommit: Commit);

        // Assert
        starting.Kind.ShouldBeNull();
    }

    [Fact]
    public void RecordsTheFoundryCommitItWasBegunUnder()
    {
        // Act
        StartingRun starting = Begin(new DispatchContext.Fresh("feat/42-test-issue"));

        // Assert
        starting.FoundryCommit.ShouldBe(Commit);
    }

    [Fact]
    public void WhenBegunWithoutACommit_TheCommitIsUnknown()
    {
        // Act
        StartingRun starting = Begin(new DispatchContext.Fresh("feat/42-test-issue"), foundryCommit: null);

        // Assert
        starting.FoundryCommit.ShouldBeNull();
    }

    [Fact]
    public void ACompletedRunStillCarriesTheKindAndCommit()
    {
        // Arrange
        ActiveRun active = Begin(new DispatchContext.Fresh("feat/42-test-issue"))
            .Activate(ContainerId.From("container-1"), BranchName.From("feat/42-test-issue"), MonitoredRepositoryId.New());
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
            containerOutput: null,
            RunVerdict.Done([]),
            pullRequestText: null);

        // Act
        CompletedRun completed = publishing.Complete(0, publishing.BranchName, pullRequestUrl: null);

        // Assert
        completed.ShouldSatisfyAllConditions(
            () => active.Kind.ShouldBe(DispatchContextKind.Fresh),
            () => active.FoundryCommit.ShouldBe(Commit),
            () => completed.Kind.ShouldBe(DispatchContextKind.Fresh),
            () => completed.FoundryCommit.ShouldBe(Commit));
    }

    [Fact]
    public void ARunThatFailsBeforeActivationStillCarriesTheKindAndCommit()
    {
        // Act
        FailedRun failed = Begin(new DispatchContext.Triage()).Fail(new FailureReason.ContainerError("docker unreachable"));

        // Assert
        failed.ShouldSatisfyAllConditions(
            () => failed.Kind.ShouldBe(DispatchContextKind.Triage),
            () => failed.FoundryCommit.ShouldBe(Commit));
    }
}
