using Foundry.Modules.Improvement.Domain.Snapshots;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.Snapshots;

public sealed class PointInTimeEntriesTests
{
    [Theory]
    [InlineData("improvement.outbox_dead_letters", true)]
    [InlineData("improvement.outbox_dead_letters.by_type.SomeEvent", true)]
    [InlineData("settings.never_used.at_default", true)]
    [InlineData("improvement.track_record", true)]
    [InlineData("issues.never_used.states.ever", true)]
    [InlineData("workers.never_used.failure_categories.ever", true)]
    [InlineData("issues.never_used.states.window_beyond_ever", false)]
    [InlineData("workers.slot_use", false)]
    [InlineData("improvement.ready_wait.paused.p50.triage", false)]
    public void OnlyEntriesThatIgnoreTheWindowArePointInTime(string entryId, bool pointInTime)
    {
        // Act & Assert
        PointInTimeEntries.Contains(entryId).ShouldBe(pointInTime);
    }
}
