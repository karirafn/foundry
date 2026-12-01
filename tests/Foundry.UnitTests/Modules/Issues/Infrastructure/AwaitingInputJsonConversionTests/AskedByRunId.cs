using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Infrastructure.Configurations;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Infrastructure.AwaitingInputJsonConversionTests;

public sealed class AskedByRunId
{
    private static readonly DateTimeOffset AskedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static string Serialize(IReadOnlyList<Clarification> log) =>
        (string)AwaitingInputJsonConversion.ClarificationsConverter.ConvertToProvider(log)!;

    private static IReadOnlyList<Clarification> Deserialize(string json) =>
        (IReadOnlyList<Clarification>)AwaitingInputJsonConversion.ClarificationsConverter.ConvertFromProvider(json)!;

    [Fact]
    public void AnAskedRound_RoundTripsTheRunThatAsked()
    {
        // Arrange
        WorkerRunId askingRun = WorkerRunId.New();
        IReadOnlyList<Clarification> log = [Clarification.Ask([StructuredQuestionBuilder.Build()], AskedAt, askingRun)];

        // Act
        IReadOnlyList<Clarification> read = Deserialize(Serialize(log));

        // Assert
        read.ShouldHaveSingleItem().ShouldBeOfType<Clarification.Asked>().AskedByRunId.ShouldBe(askingRun);
    }

    [Fact]
    public void AnAskedRoundStoredBeforeItsRunWasRecorded_ReadsWithNoRun()
    {
        // Arrange
        const string Stored =
            """[{"kind":"asked","questions":[{"question":"Which database?","context":"Two are configured.","recommendation":null}],"input":null,"askedAt":"2026-12-01T09:00:00+00:00","answeredAt":null}]""";

        // Act
        IReadOnlyList<Clarification> read = Deserialize(Stored);

        // Assert
        read.ShouldHaveSingleItem().ShouldBeOfType<Clarification.Asked>().AskedByRunId.ShouldBeNull();
    }
}
