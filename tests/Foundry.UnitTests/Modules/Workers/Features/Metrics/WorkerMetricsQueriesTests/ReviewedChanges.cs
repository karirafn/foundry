using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class ReviewedChanges : WorkerMetricsQueriesFixture
{
    private const string ReviewedCommit = "0123456789abcdef0123456789abcdef01234567";

    private readonly IssueId _issueId = IssueId.New();

    [Fact]
    public async Task EachAddedRangeCarriesTheClassOfItsPath()
    {
        // Arrange
        CompletedRun review = await ReviewAsync(T0, [new AddedLineRange("src/a.cs", 1, 3), new AddedLineRange("tests/a_test.go", 5, 5)]);

        // Act
        IReadOnlyList<ReviewedChange> changes = await ChangesAsync(_issueId);

        // Assert
        ReviewedChange change = changes.ShouldHaveSingleItem();
        change.ShouldSatisfyAllConditions(
            () => (change.IssueId, change.RunId, change.ReviewedAt).ShouldBe((_issueId.Value, review.Id, T0)),
            () => change.Paths.ShouldBe(
            [
                new ReviewedPath("src/a.cs", ReviewedPathStatus.Modified, ReviewedPathClass.Production),
                new ReviewedPath("tests/a_test.go", ReviewedPathStatus.Modified, ReviewedPathClass.Test),
            ]),
            () => change.AddedLines.ShouldBe(
            [
                new ReviewedLineRange("src/a.cs", 1, 3, ReviewedPathClass.Production),
                new ReviewedLineRange("tests/a_test.go", 5, 5, ReviewedPathClass.Test),
            ]),
            () => (change.AddedLineCount(ReviewedPathClass.Production), change.AddedLineCount(ReviewedPathClass.Test)).ShouldBe((3, 1)));
    }

    [Fact]
    public async Task ARangeWhosePathIsNotAChangedPathIsClassifiedByItsPath()
    {
        // Arrange
        StartingRun starting = Starting(WorkerRole.Review, _issueId);
        starting.RecordSuppliedReviewFacts(new SuppliedReviewFacts(
            PullRequestUrl.From("https://github.com/acme/app/pull/7"),
            CommitSha.From(ReviewedCommit),
            patchId: null,
            classifiedPaths: [],
            criteria: [],
            addedLines: [new AddedLineRange("docs/guide.md", 1, 2)]));
        await CompleteAsync(starting.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New()), T0);

        // Act
        IReadOnlyList<ReviewedChange> changes = await ChangesAsync(_issueId);

        // Assert
        changes.ShouldHaveSingleItem().AddedLines.ShouldBe([new ReviewedLineRange("docs/guide.md", 1, 2, ReviewedPathClass.Other)]);
    }

    [Fact]
    public async Task TheLatestCompletedReviewWithFactsIsTheIssuesChangeEvenWhenItWasCarried()
    {
        // Arrange
        CompletedRun original = await ReviewAsync(T0, [new AddedLineRange("src/a.cs", 1, 1)]);
        StartingRun next = Starting(WorkerRole.Review, _issueId);
        next.RecordSuppliedReviewFacts(Facts(addedLines: [new AddedLineRange("src/a.cs", 1, 9)]));
        CompletedRun carried = await CompleteCarriedAsync(
            next,
            original.ReviewVerdict!.CarryTo("fedcba9876543210fedcba9876543210fedcba98", original.Id),
            T0.AddHours(1));
        await CompleteAsync(Active(WorkerRole.Implement, _issueId), T0.AddHours(2));

        // Act
        IReadOnlyList<ReviewedChange> changes = await ChangesAsync(_issueId);

        // Assert
        ReviewedChange change = changes.ShouldHaveSingleItem();
        (change.RunId, change.AddedLineCount(ReviewedPathClass.Production)).ShouldBe((carried.Id, 9));
    }

    [Fact]
    public async Task AFailedReviewIsNotTheIssuesChange()
    {
        // Arrange
        CompletedRun completed = await ReviewAsync(T0, [new AddedLineRange("src/a.cs", 1, 1)]);
        StartingRun failing = Starting(WorkerRole.Review, _issueId);
        failing.RecordSuppliedReviewFacts(Facts(addedLines: [new AddedLineRange("src/a.cs", 1, 9)]));
        await FailAsync(failing.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New()), T0.AddHours(1));

        // Act
        IReadOnlyList<ReviewedChange> changes = await ChangesAsync(_issueId);

        // Assert
        changes.ShouldHaveSingleItem().RunId.ShouldBe(completed.Id);
    }

    [Fact]
    public async Task FactsWithoutAddedLinesAreAChangeWithNoAddedLines()
    {
        // Arrange
        await ReviewAsync(T0, addedLines: null);

        // Act
        IReadOnlyList<ReviewedChange> changes = await ChangesAsync(_issueId);

        // Assert
        changes.ShouldHaveSingleItem().AddedLines.ShouldBeEmpty();
    }

    [Fact]
    public async Task OnlyTheAskedIssuesWithAReviewWithFactsAreReturned()
    {
        // Arrange
        await ReviewAsync(T0, [new AddedLineRange("src/a.cs", 1, 1)]);
        await ReviewAsync(T0, [new AddedLineRange("src/a.cs", 1, 1)], IssueId.New());
        IssueId withoutFacts = IssueId.New();
        await CompleteAsync(Active(WorkerRole.Implement, withoutFacts), T0);

        // Act
        IReadOnlyList<ReviewedChange> changes = await ChangesAsync(_issueId, withoutFacts);

        // Assert
        changes.Select(change => change.IssueId).ShouldBe([_issueId.Value]);
    }

    private Task<IReadOnlyList<ReviewedChange>> ChangesAsync(params IssueId[] issueIds) =>
        Sut.GetLatestReviewedChangesAsync([.. issueIds.Select(id => id.Value)], Ct);

    private Task<CompletedRun> ReviewAsync(DateTimeOffset at, IReadOnlyList<AddedLineRange>? addedLines, IssueId? issueId = null)
    {
        StartingRun starting = Starting(WorkerRole.Review, issueId ?? _issueId);
        starting.RecordSuppliedReviewFacts(Facts(addedLines: addedLines));
        ActiveRun active = starting.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New());
        RecordedReviewVerdict verdict = new(
            "Summary.",
            [],
            [],
            [],
            new ReviewTests(ReviewTestsAssessment.Adequate, "Covered.", []),
            ReviewVerdictOutcome.Approved,
            ReviewedCommit,
            "patch-id");
        return CompleteAsync(active, at, reviewVerdict: verdict);
    }
}
