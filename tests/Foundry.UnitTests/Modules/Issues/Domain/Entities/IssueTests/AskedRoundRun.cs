using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.IssueTests;

public sealed class AskedRoundRun
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WhenAnImplementRunAsks_TheRoundRecordsThatRun()
    {
        // Arrange
        WorkerRunId askingRun = WorkerRunId.New();
        InProgressIssue inProgress = new IssueBuilder().WithWorkerRunId(askingRun).InProgress();

        // Act
        AwaitingInputIssue awaiting = inProgress.MarkAwaitingInput(
            "feat/1-test",
            pullRequestUrl: null,
            branchHasCommits: false,
            [StructuredQuestionBuilder.Build()],
            Now,
            Now);

        // Assert
        awaiting.OpenClarification.ShouldNotBeNull().AskedByRunId.ShouldBe(askingRun);
    }
}
