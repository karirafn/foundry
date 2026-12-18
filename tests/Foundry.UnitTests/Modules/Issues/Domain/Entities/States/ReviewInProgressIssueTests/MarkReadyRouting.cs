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

/// <summary>
/// A review that goes to a person as it stands reaches review only once its pull request is marked ready (ADR 0120).
/// </summary>
public sealed class MarkReadyRouting
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private static readonly RevisionTrigger.ReviewFindings Findings =
        new([], [new ReviewUnmetCriterion("AC1", "Ships the font.", "The font file is missing.")], ReviewTestsAssessment.Adequate, "Covered.");

    private static ReviewInProgressIssue GoingToAPerson() =>
        new IssueBuilder()
            .WithGateRevertedPaths(["wwwroot/fonts/Archivo.woff2"])
            .WithVerifiedHeadSha(Head)
            .ReviewInProgress();

    [Fact]
    public void WhenThePullRequestIsUnmarked_EntersMarkReadyPendingCarryingTheReviewedCommit()
    {
        // Arrange
        ReviewInProgressIssue reviewing = GoingToAPerson();

        // Act
        Issue next = reviewing.ResolveVerdict(ReviewVerdictOutcome.ChangesRequested, patchId: null, Findings, DateTimeOffset.UtcNow);

        // Assert
        MarkReadyPendingIssue pending = next.ShouldBeOfType<MarkReadyPendingIssue>();
        pending.ShouldSatisfyAllConditions(
            () => pending.Id.ShouldBe(reviewing.Id),
            () => pending.VerifiedHeadSha.ShouldBe(reviewing.ReviewedCommit),
            () => reviewing.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueMarkReadyPending>()
                .IssueNumber.ShouldBe(reviewing.IssueNumber));
    }

    [Fact]
    public void WhenThePullRequestIsMarkedReady_EntersReviewWithoutMarkReadyPending()
    {
        // Arrange
        ReviewInProgressIssue reviewing = GoingToAPerson();
        reviewing.RecordPullRequestMarkedReady(reviewing.PullRequestUrl);

        // Act
        Issue next = reviewing.ResolveVerdict(ReviewVerdictOutcome.ChangesRequested, patchId: null, Findings, DateTimeOffset.UtcNow);

        // Assert
        next.ShouldBeOfType<ReviewIssue>().IsPullRequestMarkedReady.ShouldBeTrue();
        reviewing.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<IssueInReview>();
    }
}
