using System.Text.Json;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.RevertedFilesRestoreOutcomeTests;

public sealed class JsonRoundTrip
{
    public static TheoryData<RevertedFilesRestoreOutcome> Outcomes() =>
    [
        new RevertedFilesRestoreOutcome.Pushed(CommitSha.From("4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9"), 2),
        new RevertedFilesRestoreOutcome.Refused(
        [
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.BlobUnreachable, "fonts/Archivo latin.woff2"),
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.PathChanged, "img/logo.png"),
        ]),
        new RevertedFilesRestoreOutcome.Refused([new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.StaleHead, null)]),
        new RevertedFilesRestoreOutcome.Failed("could not reach the repository"),
    ];

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void TheCompletionEvent_RoundTripsThroughTheOutboxWithItsOutcome(RevertedFilesRestoreOutcome outcome)
    {
        // Arrange
        RevertedFilesRestoreCompleted completed = new(Foundry.Modules.Monitoring.Contracts.MonitoredRepositoryId.New(), 42, outcome);

        // Act
        RevertedFilesRestoreCompleted? read = JsonSerializer.Deserialize<RevertedFilesRestoreCompleted>(
            JsonSerializer.Serialize(completed, OutboxSerializerOptions.Default),
            OutboxSerializerOptions.Default);

        // Assert
        read.ShouldBe(completed);
    }

    [Fact]
    public void ARefusal_IsWrittenWithTheReasonTokensThePublisherPrints()
    {
        // Arrange
        RevertedFilesRestoreOutcome refused = new RevertedFilesRestoreOutcome.Refused(
        [
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.StaleHead, null),
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.PathChanged, "a b.png"),
        ]);

        // Act
        string json = JsonSerializer.Serialize(refused);

        // Assert
        json.ShouldBe("""{"kind":"refused","reasons":[{"reason":"stale_head"},{"reason":"path_changed","path":"a b.png"}]}""");
    }

    [Theory]
    [InlineData("""{"kind":"pushed","files":1}""")]
    [InlineData("""{"kind":"refused"}""")]
    [InlineData("""{"kind":"refused","reasons":[{"reason":"odd"}]}""")]
    [InlineData("""{"kind":"failed"}""")]
    [InlineData("""{"kind":"maybe"}""")]
    public void AMalformedOutcome_IsRejected(string json)
    {
        Should.Throw<JsonException>(() => JsonSerializer.Deserialize<RevertedFilesRestoreOutcome>(json));
    }
}
