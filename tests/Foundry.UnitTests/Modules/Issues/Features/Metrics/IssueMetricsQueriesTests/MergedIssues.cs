using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class MergedIssues : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task AMergedIssueIsReturnedWithItsRepositoryAndCompletionTime()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        CompletedIssue merged = await AddAsync(NewIssue(repositoryId).WithCompletedAt(T0).Merged());

        // Act
        IReadOnlyList<MergedIssue> issues = await MergedAsync();

        // Assert
        issues.ShouldBe([new MergedIssue(merged.Id, repositoryId, T0, Kind: null)]);
    }

    [Fact]
    public async Task AMergedIssueCarriesItsLabelledKind()
    {
        // Arrange
        await AddAsync(NewIssue().WithKindClassification(new KindClassification.Labelled(IssueKind.Bug)).WithCompletedAt(T0).Merged());

        // Act
        IReadOnlyList<MergedIssue> issues = await MergedAsync();

        // Assert
        issues.ShouldHaveSingleItem().Kind.ShouldBe("bug");
    }

    [Fact]
    public async Task AMergedIssueCarriesTheKindTriageJudgedWhenNoLabelDecidedIt()
    {
        // Arrange
        await AddAsync(NewIssue().WithCompletedAt(T0).MergedFromTriage(IssueKind.Bug));

        // Act
        IReadOnlyList<MergedIssue> issues = await MergedAsync();

        // Assert
        issues.ShouldHaveSingleItem().Kind.ShouldBe("bug");
    }

    [Fact]
    public async Task AMergedIssueCarriesItsLabelledKindOverTheKindTriageJudged()
    {
        // Arrange
        await AddAsync(NewIssue()
            .WithKindClassification(new KindClassification.Labelled(IssueKind.Feature))
            .WithCompletedAt(T0)
            .MergedFromTriage(IssueKind.Bug));

        // Act
        IReadOnlyList<MergedIssue> issues = await MergedAsync();

        // Assert
        issues.ShouldHaveSingleItem().Kind.ShouldBe("feature");
    }

    [Fact]
    public async Task AnIssueClosedWithoutAMergeIsLeftOut()
    {
        // Arrange
        await AddAsync(NewIssue().WithCompletedAt(T0).Completed());

        // Act
        IReadOnlyList<MergedIssue> issues = await MergedAsync();

        // Assert
        issues.ShouldBeEmpty();
    }

    [Fact]
    public async Task OnlyIssuesCompletedInTheHalfOpenWindowAreReturnedNewestFirst()
    {
        // Arrange
        await AddAsync(NewIssue().WithCompletedAt(WindowStart.AddTicks(-1)).Merged());
        CompletedIssue first = await AddAsync(NewIssue().WithCompletedAt(WindowStart).Merged());
        CompletedIssue later = await AddAsync(NewIssue().WithCompletedAt(T0).Merged());
        await AddAsync(NewIssue().WithCompletedAt(WindowEnd).Merged());

        // Act
        IReadOnlyList<MergedIssue> issues = await MergedAsync();

        // Assert
        issues.Select(issue => issue.IssueId).ShouldBe([later.Id, first.Id]);
    }

    [Fact]
    public async Task AWindowThatDoesNotEndAfterItStartsIsRejected()
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => Sut.GetMergedIssuesAsync(WindowEnd, WindowStart, Ct));
    }

    private Task<IReadOnlyList<MergedIssue>> MergedAsync() => Sut.GetMergedIssuesAsync(WindowStart, WindowEnd, Ct);
}
