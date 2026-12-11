using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class FirstTransition : IssueMetricsQueriesFixture
{
    [Fact]
    public async Task WithNoTransitionRowTheFirstTransitionIsUnknown()
    {
        // Act
        DateTimeOffset? first = await Sut.GetFirstTransitionAtAsync(Ct);

        // Assert
        first.ShouldBeNull();
    }

    [Fact]
    public async Task TheFirstTransitionIsTheEarliestRowEnteredAt()
    {
        // Arrange
        await AddAsync(NewIssue(at: T0.AddDays(2)).TriageQueued());
        await AddAsync(NewIssue(at: T0.AddHours(3)).TriageQueued());
        await AddAsync(NewIssue(at: T0.AddDays(1)).TriageQueued());

        // Act
        DateTimeOffset? first = await Sut.GetFirstTransitionAtAsync(Ct);

        // Assert
        first.ShouldBe(T0.AddHours(3));
    }
}
