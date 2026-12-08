using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class OutboxDeadLetters : MetricsPacketBuilderFixture
{
    private const string Total = "improvement.outbox_dead_letters";
    private const string ByType = "improvement.outbox_dead_letters.by_type.";

    [Fact]
    public async Task WhenThereAreDeadLetters_TheTotalCountsThemAll()
    {
        // Arrange
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Issues.Contracts.IssueDetected", 9));
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Workers.Contracts.RunFailed", 2));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, Total).Value.ShouldBe(11m);
    }

    [Fact]
    public async Task WhenThereAreDeadLetters_EachEventTypeHasAnEntryKeyedByItsShortName()
    {
        // Arrange
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Issues.Contracts.IssueDetected", 9));
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Workers.Contracts.RunFailed", 2));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.Entries.Where(e => e.Id.Value.StartsWith(ByType, StringComparison.Ordinal))
            .Select(e => (Id: e.Id.Value, e.Value))
            .OrderBy(e => e.Value)
            .ShouldBe([(ByType + "RunFailed", 2m), (ByType + "IssueDetected", 9m)]);
    }

    [Fact]
    public async Task WhenTwoNamespacesShareAShortName_EachTypeIsKeyedByItsFullName()
    {
        // Arrange
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Issues.Contracts.Detected", 1));
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Monitoring.Contracts.Detected", 3));
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Workers.Contracts.RunFailed", 2));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.Entries.Where(e => e.Id.Value.StartsWith(ByType, StringComparison.Ordinal))
            .Select(e => (Id: e.Id.Value, e.Value))
            .OrderBy(e => e.Value)
            .ShouldBe(
            [
                (ByType + "Foundry.Modules.Issues.Contracts.Detected", 1m),
                (ByType + "RunFailed", 2m),
                (ByType + "Foundry.Modules.Monitoring.Contracts.Detected", 3m),
            ]);
    }

    [Fact]
    public async Task WhenThereIsNoDeadLetter_TheTotalIsACountedZeroAndNoTypeEntryExists()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry total = Entry(packet, Total);
        (total.Value, total.NoData).ShouldBe((0m, false));
        packet.Entries.ShouldNotContain(e => e.Id.Value.StartsWith(ByType, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheEntriesAreLowerIsBetterWithNoDenominator()
    {
        // Arrange
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Issues.Contracts.IssueDetected", 9));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry[] entries = [Entry(packet, Total), Entry(packet, ByType + "IssueDetected")];
        entries.ShouldAllBe(e => e.Direction == MetricDirection.LowerIsBetter && e.Denominator == null);
    }

    [Fact]
    public async Task TheDefinitionsSayEveryDeadLetterCountsRegardlessOfTheWindow()
    {
        // Arrange
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Issues.Contracts.IssueDetected", 9));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        Entry(packet, Total).Definition.ShouldStartWith("(21) ");
        Entry(packet, Total).Definition.ShouldContain("regardless of the window");
        Entry(packet, ByType + "IssueDetected").Definition.ShouldContain("of event type IssueDetected");
    }

    [Fact]
    public async Task ARecomputeOverAnyWindowCountsEveryDeadLetter()
    {
        // Arrange
        DeadLetters.Counts.Add(new OutboxDeadLetterCount("Foundry.Modules.Issues.Contracts.IssueDetected", 9));

        // Act
        Result<MetricEntry> result = await RecomputeAsync(Total, Now.AddHours(-1), Now);

        // Assert
        result.ShouldBeOfType<Result<MetricEntry>.Success>().Value.Value.ShouldBe(9m);
    }
}
