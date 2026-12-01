using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Polling;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.Entities.MissedWebhookChangeTests;

public sealed class Record
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WhenNoCategoryIsGiven_Throws()
    {
        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(
            () => MissedWebhookChange.Record(MonitoredRepositoryId.New(), PollChanges.None, Now));

        // Assert
        exception.ParamName.ShouldBe("categories");
    }
}
