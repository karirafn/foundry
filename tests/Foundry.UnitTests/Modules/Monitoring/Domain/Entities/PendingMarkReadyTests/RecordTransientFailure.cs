using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.Entities.PendingMarkReadyTests;

public sealed class RecordTransientFailure
{
    private static readonly DateTimeOffset EnteredAt = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = EnteredAt.AddSeconds(5);

    private static PendingMarkReady Start() => PendingMarkReady.Start(MonitoredRepositoryId.New(), 42, EnteredAt);

    [Fact]
    public void BacksOffFromThirtySecondsDoublingEachFailure()
    {
        // Arrange
        PendingMarkReady sut = Start();
        List<TimeSpan> backoffs = [];

        // Act
        for (int failure = 1; failure < PendingMarkReady.MaxTransientFailures; failure++)
        {
            sut.RecordTransientFailure(Now).ShouldBeFalse();
            backoffs.Add(sut.NextAttemptAt!.Value - Now);
        }

        // Assert
        backoffs.ShouldBe(
        [
            TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(120),
            TimeSpan.FromSeconds(240),
        ]);
    }

    [Fact]
    public void WhenTheFifthFailureIsRecorded_ReportsTheBudgetExhausted()
    {
        // Arrange
        PendingMarkReady sut = Start();
        for (int failure = 1; failure < PendingMarkReady.MaxTransientFailures; failure++)
        {
            sut.RecordTransientFailure(Now);
        }

        // Act
        bool exhausted = sut.RecordTransientFailure(Now);

        // Assert
        exhausted.ShouldBeTrue();
        sut.TransientFailures.ShouldBe(5);
    }

    [Fact]
    public void WhileBackingOff_IsNotDueBeforeTheNextAttempt()
    {
        // Arrange
        PendingMarkReady sut = Start();

        // Act
        sut.RecordTransientFailure(Now);

        // Assert
        sut.ShouldSatisfyAllConditions(
            () => sut.IsDue(Now.AddSeconds(29)).ShouldBeFalse(),
            () => sut.IsDue(Now.AddSeconds(30)).ShouldBeTrue());
    }
}
