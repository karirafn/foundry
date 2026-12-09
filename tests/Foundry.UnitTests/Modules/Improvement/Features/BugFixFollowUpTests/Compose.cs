using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet.MergedWork;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.BugFixFollowUpTests;

public sealed class Compose
{
    private static readonly DateTimeOffset To = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset From = To.AddDays(-30);

    // Its 14-day period ends one day before the window's end, so it is matured while the fixes after it are not.
    private static readonly DateTimeOffset Matured = To.AddDays(-15);

    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();
    private readonly List<MergedIssue> _merged = [];
    private readonly List<ReviewedChange> _changes = [];

    [Fact]
    public void AMergeABugFixFollowedOnASharedProductionPathHasAFollowUp()
    {
        // Arrange
        MergedIssue merge = Merge(Matured, kind: "feature", Production("src/a.cs"));
        Merge(Matured.AddDays(3), kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry repository = OwnRepository(entries);
        repository.ShouldSatisfyAllConditions(
            () => (repository.Value, repository.Denominator, repository.UnknownCount).ShouldBe((1m, 1m, (int?)0)),
            () => repository.RepositoryId.ShouldBe(_repositoryId),
            () => repository.IssueIds.ShouldBe([merge.IssueId.Value]),
            () => repository.Direction.ShouldBe(MetricDirection.LowerIsBetter));
    }

    [Fact]
    public void TheTotalCountsEveryRepository()
    {
        // Arrange
        MonitoredRepositoryId other = MonitoredRepositoryId.New();
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(1), kind: "bug", Production("src/a.cs"));
        Merge(Matured, other, kind: null, Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry total = Total(entries);
        total.ShouldSatisfyAllConditions(
            () => (total.Value, total.Denominator).ShouldBe((1m, 2m)),
            () => total.RepositoryId.ShouldBeNull(),
            () => total.Direction.ShouldBe(MetricDirection.LowerIsBetter));
        Entry(entries, $"improvement.bug_fix_follow_up.{other.Value}").Value.ShouldBe(0m);
    }

    [Fact]
    public void PathsOfClassTestOrOtherNeverMatch()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"), Path("tests/a.cs", ReviewedPathClass.Test), Path("docs/a.md", ReviewedPathClass.Other));
        Merge(Matured.AddDays(1), kind: "bug", Path("tests/a.cs", ReviewedPathClass.Test), Path("docs/a.md", ReviewedPathClass.Other));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (OwnRepository(entries).Value, OwnRepository(entries).Denominator).ShouldBe((0m, 1m));
    }

    [Fact]
    public void ADeletedProductionPathMatches()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(1), kind: "bug", new ReviewedPath("src/a.cs", ReviewedPathStatus.Deleted, ReviewedPathClass.Production));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).Value.ShouldBe(1m);
    }

    [Fact]
    public void PathsMatchByOrdinalComparison()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(1), kind: "bug", Production("src/A.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).Value.ShouldBe(0m);
    }

    [Theory]
    [InlineData("feature")]
    [InlineData("refactor")]
    [InlineData("documentation")]
    [InlineData(null)]
    public void ALaterMergeThatIsNotABugFixIsNoFollowUp(string? kind)
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(1), kind, Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).Value.ShouldBe(0m);
    }

    [Fact]
    public void ABugFixInAnotherRepositoryIsNoFollowUp()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(1), MonitoredRepositoryId.New(), kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).Value.ShouldBe(0m);
    }

    [Fact]
    public void ABugFixCompletedExactlyFourteenDaysAfterTheMergeIsAFollowUp()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(14), kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).Value.ShouldBe(1m);
    }

    [Fact]
    public void ABugFixCompletedMoreThanFourteenDaysAfterTheMergeIsNoFollowUp()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(14).AddTicks(1), kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).Value.ShouldBe(0m);
    }

    [Fact]
    public void ABugFixCompletedNoLaterThanTheMergeIsNoFollowUp()
    {
        // Arrange
        MergedIssue merge = Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured, kind: "bug", Production("src/a.cs"));
        Merge(Matured.AddDays(-1), kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).IssueIds.ShouldNotContain(merge.IssueId.Value);
    }

    [Fact]
    public void AMergeThatIsItselfABugFixCountsWhenALaterBugFixSharesItsPaths()
    {
        // Arrange
        MergedIssue merge = Merge(Matured, kind: "bug", Production("src/a.cs"));
        Merge(Matured.AddDays(1), kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).IssueIds.ShouldBe([merge.IssueId.Value]);
    }

    [Fact]
    public void ABugFixIsNeverItsOwnFollowUp()
    {
        // Arrange
        Merge(Matured, kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (OwnRepository(entries).Value, OwnRepository(entries).Denominator).ShouldBe((0m, 1m));
    }

    [Fact]
    public void AMergeWithTwoFollowUpsCountsOnce()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(1), kind: "bug", Production("src/a.cs"));
        Merge(Matured.AddDays(2), kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (OwnRepository(entries).Value, OwnRepository(entries).Denominator).ShouldBe((1m, 1m));
    }

    [Fact]
    public void AMergeWhosePeriodEndsAtTheWindowStartIsMatured()
    {
        // Arrange
        Merge(From.AddDays(-14), kind: null, Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        OwnRepository(entries).Denominator.ShouldBe(1m);
    }

    [Fact]
    public void AMergeWhosePeriodEndsAtOrAfterTheWindowEndIsLeftOut()
    {
        // Arrange
        Merge(To.AddDays(-14), kind: null, Production("src/a.cs"));
        _merged.Add(new MergedIssue(IssueId.New(), _repositoryId, To.AddDays(-1), Kind: null));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry total = Total(entries);
        (total.Denominator, total.UnknownCount, total.NoData).ShouldBe((0m, (int?)0, true));
        entries.ShouldNotContain(e => e.RepositoryId == _repositoryId);
    }

    [Fact]
    public void AMergeWhosePeriodEndedBeforeTheWindowIsLeftOut()
    {
        // Arrange
        Merge(From.AddDays(-14).AddTicks(-1), kind: null, Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Total(entries).Denominator.ShouldBe(0m);
    }

    [Fact]
    public void AMaturedMergeWithNoReviewFactsIsUnknown()
    {
        // Arrange
        _merged.Add(new MergedIssue(IssueId.New(), _repositoryId, Matured, Kind: null));
        Merge(Matured.AddDays(1), kind: "bug", Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry repository = OwnRepository(entries);
        (repository.Value, repository.Denominator, repository.UnknownCount).ShouldBe((0m, 0m, (int?)1));
        Total(entries).UnknownCount.ShouldBe(1);
    }

    [Fact]
    public void AMergeWithNoSharingFixWhileACandidateFixHasNoReviewFactsIsUnknown()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(1), kind: "bug", Production("src/b.cs"));
        _merged.Add(new MergedIssue(IssueId.New(), _repositoryId, Matured.AddDays(2), MergedIssue.BugKind));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry repository = OwnRepository(entries);
        (repository.Denominator, repository.UnknownCount).ShouldBe((0m, (int?)1));
    }

    [Fact]
    public void AMergeWithASharingFixIsAFollowUpEvenWhenAnotherCandidateFixHasNoReviewFacts()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));
        Merge(Matured.AddDays(1), kind: "bug", Production("src/a.cs"));
        _merged.Add(new MergedIssue(IssueId.New(), _repositoryId, Matured.AddDays(2), MergedIssue.BugKind));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry repository = OwnRepository(entries);
        (repository.Value, repository.Denominator, repository.UnknownCount).ShouldBe((1m, 1m, (int?)0));
    }

    [Fact]
    public void TheEntriesNameTheMergesWithAFollowUpNewestFirst()
    {
        // Arrange
        MergedIssue older = Merge(Matured.AddDays(-2), kind: null, Production("src/a.cs"));
        MergedIssue newer = Merge(Matured.AddDays(-1), kind: null, Production("src/b.cs"));
        Merge(Matured, kind: null, Production("src/c.cs"));
        Merge(Matured.AddDays(3), kind: "bug", Production("src/a.cs"), Production("src/b.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Total(entries).IssueIds.ShouldBe([newer.IssueId.Value, older.IssueId.Value]);
    }

    [Fact]
    public void WithNoMaturedMergeOnlyTheTotalExistsWithNoData()
    {
        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry total = entries.ShouldHaveSingleItem();
        (total.Id.Value, total.NoData, total.Value).ShouldBe(("improvement.bug_fix_follow_up.all", true, (decimal?)0m));
    }

    [Fact]
    public void TheDefinitionsSayTheyCountABugFixTouchingRecentWorkNotARegression()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.ShouldAllBe(e => e.Definition.StartsWith("(24) ")
            && e.Definition.Contains("a bug fix touching recent work")
            && e.Definition.Contains("not a regression")
            && e.Definition.Contains("fixes made outside Foundry are not seen")
            && e.Definition.Contains("as of its last review")
            && e.Definition.Contains("younger than 14 days at the window's end are left out"));
    }

    [Fact]
    public void TheEntriesOfTheFamilyShareOneTemplate()
    {
        // Arrange
        Merge(Matured, kind: null, Production("src/a.cs"));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.Select(e => e.Family.Template).Distinct().ShouldHaveSingleItem();
    }

    [Fact]
    public void TheFamilyIsAGroupedFamilyWithATotal()
    {
        // Act & Assert
        ImprovementMetricIds.GroupedFamilies.ShouldContain(new SourceFamily("improvement.bug_fix_follow_up", 24, HasTotal: true));
    }

    private IReadOnlyList<MetricEntry> Run() => BugFixFollowUpComposer.Compose(From, To, _merged, _changes);

    private MergedIssue Merge(DateTimeOffset completedAt, string? kind, params ReviewedPath[] paths) =>
        Merge(completedAt, _repositoryId, kind, paths);

    private MergedIssue Merge(
        DateTimeOffset completedAt,
        MonitoredRepositoryId repositoryId,
        string? kind,
        params ReviewedPath[] paths)
    {
        MergedIssue issue = new(IssueId.New(), repositoryId, completedAt, kind);
        _merged.Add(issue);
        _changes.Add(new ReviewedChange(issue.IssueId.Value, WorkerRunId.New(), completedAt.AddMinutes(-5), paths, []));
        return issue;
    }

    private static ReviewedPath Production(string path) => Path(path, ReviewedPathClass.Production);

    private static ReviewedPath Path(string path, ReviewedPathClass pathClass) => new(path, ReviewedPathStatus.Modified, pathClass);

    private MetricEntry OwnRepository(IReadOnlyList<MetricEntry> entries) =>
        Entry(entries, $"improvement.bug_fix_follow_up.{_repositoryId.Value}");

    private static MetricEntry Total(IReadOnlyList<MetricEntry> entries) => Entry(entries, "improvement.bug_fix_follow_up.all");

    private static MetricEntry Entry(IReadOnlyList<MetricEntry> entries, string id) => entries.Single(e => e.Id.Value == id);
}
