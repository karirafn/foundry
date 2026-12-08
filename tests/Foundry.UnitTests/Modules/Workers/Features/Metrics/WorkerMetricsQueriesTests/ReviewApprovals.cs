using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class ReviewApprovals : WorkerMetricsQueriesFixture
{
    private const string ReviewedCommit = "0123456789abcdef0123456789abcdef01234567";

    private readonly IssueId _issueId = IssueId.New();

    [Fact]
    public async Task BothApprovalOutcomesAreReturnedWithTheirIssueRunAndCompletionTime()
    {
        // Arrange
        CompletedRun approved = await ReviewAsync(ReviewVerdictOutcome.Approved, T0);
        IssueId otherIssue = IssueId.New();
        CompletedRun forPerson = await ReviewAsync(ReviewVerdictOutcome.ApprovedForPerson, T0.AddHours(1), otherIssue);

        // Act
        IReadOnlyList<ReviewApproval> approvals = await ApprovalsAsync();

        // Assert
        approvals.ShouldBe(
        [
            new ReviewApproval(_issueId.Value, approved.Id, T0, ReviewVerdictOutcome.Approved, null),
            new ReviewApproval(otherIssue.Value, forPerson.Id, T0.AddHours(1), ReviewVerdictOutcome.ApprovedForPerson, null),
        ]);
    }

    [Fact]
    public async Task ARequestForChangesIsNoApprovalButEndsThePreviousOne()
    {
        // Arrange
        await ReviewAsync(ReviewVerdictOutcome.Approved, T0);
        await ReviewAsync(ReviewVerdictOutcome.ChangesRequested, T0.AddHours(2));

        // Act
        IReadOnlyList<ReviewApproval> approvals = await ApprovalsAsync();

        // Assert
        approvals.Select(a => (a.CompletedAt, a.NextReviewCompletedAt)).ShouldBe([(T0, (DateTimeOffset?)T0.AddHours(2))]);
    }

    [Fact]
    public async Task TheNextReviewIsTheSameIssuesEarliestLaterReviewEvenAfterTheWindow()
    {
        // Arrange
        await ReviewAsync(ReviewVerdictOutcome.Approved, T0);
        await ReviewAsync(ReviewVerdictOutcome.Approved, WindowEnd.AddHours(3));
        await ReviewAsync(ReviewVerdictOutcome.Approved, WindowEnd.AddHours(1));
        await ReviewAsync(ReviewVerdictOutcome.ChangesRequested, T0.AddMinutes(30), IssueId.New());

        // Act
        IReadOnlyList<ReviewApproval> approvals = await ApprovalsAsync();

        // Assert
        approvals.Select(a => a.NextReviewCompletedAt).ShouldBe([WindowEnd.AddHours(1)]);
    }

    [Fact]
    public async Task ACarriedApprovalIsNeitherAnApprovalNorANextReview()
    {
        // Arrange
        CompletedRun original = await ReviewAsync(ReviewVerdictOutcome.Approved, T0);
        StartingRun next = Starting(WorkerRole.Review, _issueId);
        next.RecordSuppliedReviewFacts(Facts());
        await CompleteCarriedAsync(next, original.ReviewVerdict!.CarryTo("fedcba9876543210fedcba9876543210fedcba98", original.Id), T0.AddHours(1));

        // Act
        IReadOnlyList<ReviewApproval> approvals = await ApprovalsAsync();

        // Assert
        approvals.Select(a => (a.RunId, a.NextReviewCompletedAt)).ShouldBe([(original.Id, (DateTimeOffset?)null)]);
    }

    [Fact]
    public async Task AnApprovalOutsideTheWindowIsLeftOut()
    {
        // Arrange
        await ReviewAsync(ReviewVerdictOutcome.Approved, WindowStart.AddMinutes(-1));
        await ReviewAsync(ReviewVerdictOutcome.Approved, WindowEnd, IssueId.New());

        // Act
        IReadOnlyList<ReviewApproval> approvals = await ApprovalsAsync();

        // Assert
        approvals.ShouldBeEmpty();
    }

    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetReviewApprovalsAsync(WindowEnd, WindowStart, Ct));
    }

    private Task<IReadOnlyList<ReviewApproval>> ApprovalsAsync() => Sut.GetReviewApprovalsAsync(WindowStart, WindowEnd, Ct);

    private Task<CompletedRun> ReviewAsync(ReviewVerdictOutcome outcome, DateTimeOffset at, IssueId? issueId = null)
    {
        StartingRun starting = Starting(WorkerRole.Review, issueId ?? _issueId);
        starting.RecordSuppliedReviewFacts(Facts());
        ActiveRun active = starting.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New());
        RecordedReviewVerdict verdict = new(
            "Summary.",
            [],
            [],
            [],
            new ReviewTests(ReviewTestsAssessment.Adequate, "Covered.", []),
            outcome,
            ReviewedCommit,
            "patch-id");
        return CompleteAsync(active, at, reviewVerdict: verdict);
    }
}
