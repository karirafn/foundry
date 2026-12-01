using System.Text.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Contracts.ClarificationTests;

public sealed class AskedByRunId
{
    private static readonly DateTimeOffset AskedAt = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void WhenAnAskedRoundIsAnswered_ItKeepsTheRunThatAsked()
    {
        // Arrange
        WorkerRunId askingRun = WorkerRunId.New();
        Clarification.Asked asked = Clarification.Ask([StructuredQuestionBuilder.Build()], AskedAt, askingRun);

        // Act
        Clarification.Asked answered = asked.Answer(ClarificationInput.FromComments("Use Postgres."), AskedAt.AddHours(1));

        // Assert
        answered.AskedByRunId.ShouldBe(askingRun);
    }

    [Fact]
    public void RoundsAskedByDifferentRuns_AreNotEqual()
    {
        // Arrange
        Clarification.Asked first = Clarification.Ask([StructuredQuestionBuilder.Build()], AskedAt, WorkerRunId.New());

        // Act
        Clarification.Asked second = Clarification.Ask([StructuredQuestionBuilder.Build()], AskedAt, WorkerRunId.New());

        // Assert
        first.ShouldNotBe(second);
    }

    [Fact]
    public void AnAskedRound_RoundTripsItsRunThroughTheOutboxSerializer()
    {
        // Arrange
        WorkerRunId askingRun = WorkerRunId.New();
        Clarification asked = Clarification.Ask([StructuredQuestionBuilder.Build()], AskedAt, askingRun);

        // Act
        string json = JsonSerializer.Serialize(asked, OutboxSerializerOptions.Default);
        Clarification? read = JsonSerializer.Deserialize<Clarification>(json, OutboxSerializerOptions.Default);

        // Assert
        read.ShouldBeOfType<Clarification.Asked>().AskedByRunId.ShouldBe(askingRun);
    }
}
