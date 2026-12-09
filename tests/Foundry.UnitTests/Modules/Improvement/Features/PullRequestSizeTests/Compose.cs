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

namespace Foundry.UnitTests.Modules.Improvement.Features.PullRequestSizeTests;

public sealed class Compose
{
    private static readonly DateTimeOffset Ten = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();
    private readonly List<MergedIssue> _merged = [];
    private readonly List<ReviewedChange> _changes = [];

    [Fact]
    public void AddedLinesAreTheSummedRangeLengthsGroupedByClass()
    {
        // Arrange
        Merge(Ten, Range("src/a.cs", 1, 10, ReviewedPathClass.Production), Range("src/b.cs", 5, 5, ReviewedPathClass.Production),
            Range("tests/a.cs", 3, 6, ReviewedPathClass.Test), Range("docs/a.md", 1, 100, ReviewedPathClass.Other));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry p50 = Entry(entries, "improvement.pull_request_size.p50");
        (p50.Value, p50.Denominator).ShouldBe((15m, 1m));
    }

    [Fact]
    public void APullRequestWithProductionLinesAndNoTestLineIsInTheNoTestShare()
    {
        // Arrange
        MergedIssue untested = Merge(Ten, Range("src/a.cs", 1, 3, ReviewedPathClass.Production));
        Merge(Ten.AddHours(1), Range("src/a.cs", 1, 3, ReviewedPathClass.Production), Range("tests/a.cs", 1, 1, ReviewedPathClass.Test));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry noTests = NoTestLines(entries);
        noTests.ShouldSatisfyAllConditions(
            () => (noTests.Value, noTests.Denominator).ShouldBe((1m, 2m)),
            () => noTests.RepositoryId.ShouldBe(_repositoryId),
            () => noTests.IssueIds.ShouldBe([untested.IssueId.Value]),
            () => noTests.Direction.ShouldBe(MetricDirection.LowerIsBetter));
    }

    [Fact]
    public void APullRequestWithNoProductionLineIsLeftOutOfTheNoTestShareButCountsInTheSize()
    {
        // Arrange
        Merge(Ten, Range("tests/a.cs", 1, 4, ReviewedPathClass.Test));
        Merge(Ten.AddHours(1), Range("docs/a.md", 1, 4, ReviewedPathClass.Other));
        Merge(Ten.AddHours(2));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry noTests = NoTestLines(entries);
        (noTests.Denominator, noTests.NoData, noTests.UnknownCount).ShouldBe((0m, true, 0));
        MetricEntry p90 = Entry(entries, "improvement.pull_request_size.p90");
        (p90.Value, p90.Denominator).ShouldBe((4m, 3m));
    }

    [Fact]
    public void PercentilesUseTheNearestRankAcrossRepositoriesAndPerRepository()
    {
        // Arrange
        MonitoredRepositoryId other = MonitoredRepositoryId.New();
        foreach (int lines in new[] { 10, 20, 30, 40 })
        {
            Merge(Ten.AddMinutes(lines), Range("src/a.cs", 1, lines, ReviewedPathClass.Production));
        }

        Merge(Ten, other, Range("src/a.cs", 1, 500, ReviewedPathClass.Production));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Entry(entries, "improvement.pull_request_size.p50").Value.ShouldBe(30m);
        Entry(entries, "improvement.pull_request_size.p90").Value.ShouldBe(500m);
        MetricEntry ownP90 = Entry(entries, $"improvement.pull_request_size.p90.{_repositoryId.Value}");
        (ownP90.Value, ownP90.Denominator, ownP90.RepositoryId).ShouldBe((40m, 4m, (MonitoredRepositoryId?)_repositoryId));
        Entry(entries, $"improvement.pull_request_size.p90.{other.Value}").Value.ShouldBe(500m);
    }

    [Fact]
    public void AMergedIssueWithNoReviewFactsIsUnknownPerRepositoryAndInTheTotals()
    {
        // Arrange
        MonitoredRepositoryId other = MonitoredRepositoryId.New();
        Merge(Ten, Range("src/a.cs", 1, 3, ReviewedPathClass.Production));
        _merged.Add(new MergedIssue(IssueId.New(), _repositoryId, Ten.AddHours(1), Kind: null));
        _merged.Add(new MergedIssue(IssueId.New(), other, Ten.AddHours(2), Kind: null));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry p50 = Entry(entries, "improvement.pull_request_size.p50");
        (p50.Denominator, p50.UnknownCount).ShouldBe((1m, 2));
        NoTestLines(entries).UnknownCount.ShouldBe(1);
        Entry(entries, $"improvement.pull_request_size.p90.{_repositoryId.Value}").UnknownCount.ShouldBe(1);
        MetricEntry otherNoTests = Entry(entries, $"improvement.no_test_lines.{other.Value}");
        (otherNoTests.Denominator, otherNoTests.UnknownCount).ShouldBe((0m, 1));
    }

    [Fact]
    public void TheSizeEntriesNameTheCountedIssuesNewestFirst()
    {
        // Arrange
        MergedIssue older = Merge(Ten, Range("src/a.cs", 1, 1, ReviewedPathClass.Production));
        MergedIssue newer = Merge(Ten.AddHours(1), Range("src/a.cs", 1, 1, ReviewedPathClass.Production));
        _merged.Add(new MergedIssue(IssueId.New(), _repositoryId, Ten.AddHours(2), Kind: null));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Entry(entries, "improvement.pull_request_size.p50").IssueIds.ShouldBe([newer.IssueId.Value, older.IssueId.Value]);
    }

    [Fact]
    public void WithNoMergedIssueTheTotalsHaveNoDataAndNoRepositoryEntryExists()
    {
        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.Select(e => e.Id.Value).ShouldBe(["improvement.pull_request_size.p50", "improvement.pull_request_size.p90"]);
        entries.ShouldAllBe(e => e.NoData && e.Value == null);
    }

    [Fact]
    public void TheDefinitionsSayThePullRequestIsReadAsOfItsLastReview()
    {
        // Arrange
        Merge(Ten, Range("src/a.cs", 1, 1, ReviewedPathClass.Production));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.ShouldAllBe(e => e.Direction == MetricDirection.LowerIsBetter);
        entries.ShouldAllBe(e => e.Definition.StartsWith("(23) ")
            && e.Definition.Contains("as of its last review")
            && e.Definition.Contains("commits pushed after that review are not included"));
        NoTestLines(entries).Definition.ShouldContain("warning sign, not proof");
        Entry(entries, "improvement.pull_request_size.p50").Definition.ShouldContain("class other (documentation and images) excluded");
    }

    [Fact]
    public void TheEntriesOfAFamilyShareOneTemplate()
    {
        // Arrange
        Merge(Ten, Range("src/a.cs", 1, 1, ReviewedPathClass.Production));
        Merge(Ten, MonitoredRepositoryId.New(), Range("src/a.cs", 1, 1, ReviewedPathClass.Production));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.GroupBy(e => e.Family.Name, StringComparer.Ordinal)
            .ShouldAllBe(family => family.Select(e => e.Family.Template).Distinct().Count() == 1);
    }

    [Fact]
    public void TheFamiliesAreGroupedFamilies()
    {
        // Act & Assert
        ImprovementMetricIds.GroupedFamilies.ShouldContain(new SourceFamily("improvement.no_test_lines", 23, HasTotal: false));
        ImprovementMetricIds.GroupedFamilies.ShouldContain(new SourceFamily("improvement.pull_request_size", 23, HasTotal: true));
    }

    private IReadOnlyList<MetricEntry> Run() => PullRequestSizeComposer.Compose(_merged, _changes);

    private MergedIssue Merge(DateTimeOffset completedAt, params ReviewedLineRange[] addedLines) =>
        Merge(completedAt, _repositoryId, addedLines);

    private MergedIssue Merge(DateTimeOffset completedAt, MonitoredRepositoryId repositoryId, params ReviewedLineRange[] addedLines)
    {
        MergedIssue issue = new(IssueId.New(), repositoryId, completedAt, Kind: null);
        _merged.Add(issue);
        _changes.Add(new ReviewedChange(issue.IssueId.Value, WorkerRunId.New(), completedAt.AddMinutes(-5), [], addedLines));
        return issue;
    }

    private static ReviewedLineRange Range(string path, int start, int end, ReviewedPathClass pathClass) =>
        new(path, start, end, pathClass);

    private MetricEntry NoTestLines(IReadOnlyList<MetricEntry> entries) =>
        Entry(entries, $"improvement.no_test_lines.{_repositoryId.Value}");

    private static MetricEntry Entry(IReadOnlyList<MetricEntry> entries, string id) => entries.Single(e => e.Id.Value == id);
}
