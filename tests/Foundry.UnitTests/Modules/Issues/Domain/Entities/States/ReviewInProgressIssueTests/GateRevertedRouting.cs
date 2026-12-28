using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.States.ReviewInProgressIssueTests;

public sealed class GateRevertedRouting
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private static readonly RevisionTrigger.ReviewFindings Findings =
        new([], [new ReviewUnmetCriterion("AC1", "Ships the font.", "The font file is missing.")], ReviewTestsAssessment.Adequate, "Covered.");

    [Fact]
    public void WhenChangesAreRequestedWithFixRunsLeftAfterTheGateRevertedAFile_GoesToAPersonWithoutSpendingAFixRun()
    {
        // Arrange
        ReviewInProgressIssue reviewing = new IssueBuilder()
            .WithGateRevertedPaths(["wwwroot/fonts/Archivo.woff2"])
            .ReviewInProgress();

        reviewing.RecordPullRequestMarkedReady(reviewing.PullRequestUrl);

        // Act
        Issue next = reviewing.ResolveVerdict(ReviewVerdictOutcome.ChangesRequested, patchId: null, Findings, DateTimeOffset.UtcNow);

        // Assert
        ReviewIssue review = next.ShouldBeOfType<ReviewIssue>();
        review.ShouldSatisfyAllConditions(
            () => review.ReviewFixAttempts.ShouldBe(0),
            () => review.GateRevertedPaths.ShouldBe(["wwwroot/fonts/Archivo.woff2"]),
            () => reviewing.DomainEvents.OfType<IssueRevisionQueued>().ShouldBeEmpty(),
            () => reviewing.DomainEvents.OfType<IssueInReview>().ShouldHaveSingleItem());
    }

    [Fact]
    public void WhenApprovedOnPassedChecksWithAutoMergeAfterTheGateRevertedAFile_StillMerges()
    {
        // Arrange
        ReviewInProgressIssue reviewing = new IssueBuilder()
            .WithGateRevertedPaths(["build/out.bin"])
            .WithVerifiedHeadSha(Head)
            .WithAutoMerge(true)
            .ReviewInProgress();

        // Act
        Issue next = reviewing.ResolveVerdict(ReviewVerdictOutcome.Approved, patchId: null, Findings, DateTimeOffset.UtcNow);

        // Assert
        next.ShouldBeOfType<MergePendingIssue>();
    }

    [Fact]
    public void WhenApprovedForAPersonAfterTheGateRevertedAFile_StillRebasesBeforeReady()
    {
        // Arrange
        ReviewInProgressIssue reviewing = new IssueBuilder()
            .WithGateRevertedPaths(["build/out.bin"])
            .WithVerifiedHeadSha(Head)
            .WithAutoMerge(true)
            .ReviewInProgress();

        // Act
        Issue next = reviewing.ResolveVerdict(ReviewVerdictOutcome.ApprovedForPerson, patchId: null, Findings, DateTimeOffset.UtcNow);

        // Assert
        next.ShouldBeOfType<RebasePendingIssue>().Reason.ShouldBeOfType<RebasePendingReason.BeforeReady>();
    }
}
