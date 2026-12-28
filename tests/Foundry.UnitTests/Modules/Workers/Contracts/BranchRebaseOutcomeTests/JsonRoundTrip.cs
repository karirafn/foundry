using System.Text.Json;
using System.Text.Json.Nodes;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.BranchRebaseOutcomeTests;

public sealed class JsonRoundTrip
{
    private static readonly CommitSha Head = CommitSha.From("4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9");

    [Fact]
    public void UpToDate_RoundTripsAsItsKind() =>
        RoundTrips(new BranchRebaseOutcome.UpToDate(), """{"kind":"up_to_date"}""");

    [Fact]
    public void Clean_RoundTripsAsItsKind() =>
        RoundTrips(new BranchRebaseOutcome.Clean(), """{"kind":"clean"}""");

    [Fact]
    public void Rebased_RoundTripsWithItsHeadSha() =>
        RoundTrips(new BranchRebaseOutcome.Rebased(Head), $$"""{"kind":"rebased","head_sha":"{{Head.Value}}"}""");

    [Fact]
    public void Conflict_RoundTripsAsItsKind() =>
        RoundTrips(new BranchRebaseOutcome.Conflict(), """{"kind":"conflict"}""");

    [Fact]
    public void StaleHead_RoundTripsAsItsKind() =>
        RoundTrips(new BranchRebaseOutcome.StaleHead(), """{"kind":"stale_head"}""");

    [Fact]
    public void ForcePushProtected_RoundTripsAsItsKind() =>
        RoundTrips(new BranchRebaseOutcome.ForcePushProtected(), """{"kind":"force_push_protected"}""");

    [Fact]
    public void AlreadyUpstream_RoundTripsAsItsKind() =>
        RoundTrips(new BranchRebaseOutcome.AlreadyUpstream(), """{"kind":"already_upstream"}""");

    [Fact]
    public void NotFound_RoundTripsAsItsKind() =>
        RoundTrips(new BranchRebaseOutcome.NotFound(), """{"kind":"not_found"}""");

    [Fact]
    public void PermissionDenied_RoundTripsAsItsKind() =>
        RoundTrips(new BranchRebaseOutcome.PermissionDenied(), """{"kind":"permission_denied"}""");

    [Fact]
    public void Transient_RoundTripsWithItsReason() =>
        RoundTrips(new BranchRebaseOutcome.Transient("fetch timed out"), """{"kind":"transient","reason":"fetch timed out"}""");

    [Fact]
    public void BranchRebaseCompleted_RoundTripsThroughTheOutboxSerializer()
    {
        // Arrange
        BranchRebaseCompleted completed = new(
            MonitoredRepositoryId.From(Guid.Parse("8d1f6c38-2b7a-4f3e-9a51-0c6d2e4b7a19")),
            42,
            new DateTimeOffset(2026, 11, 30, 9, 28, 32, TimeSpan.Zero),
            new BranchRebaseOutcome.Rebased(Head));

        // Act
        string json = JsonSerializer.Serialize(completed, OutboxSerializerOptions.Default);
        BranchRebaseCompleted? read = JsonSerializer.Deserialize<BranchRebaseCompleted>(json, OutboxSerializerOptions.Default);

        // Assert
        read.ShouldBe(completed);
    }

    [Fact]
    public void ACheckCompletion_RoundTripsWithItsCheckKeyThroughTheOutboxSerializer()
    {
        // Arrange
        BranchRebaseCompleted completed = new(
            MonitoredRepositoryId.From(Guid.Parse("8d1f6c38-2b7a-4f3e-9a51-0c6d2e4b7a19")),
            42,
            default,
            new BranchRebaseOutcome.Clean(),
            CheckKey: "pr-head:default-head");

        // Act
        string json = JsonSerializer.Serialize(completed, OutboxSerializerOptions.Default);
        BranchRebaseCompleted? read = JsonSerializer.Deserialize<BranchRebaseCompleted>(json, OutboxSerializerOptions.Default);

        // Assert
        read.ShouldBe(completed);
    }

    [Fact]
    public void AQueuedPayloadWrittenWithoutACheckKey_ReadsAsARebaseCompletion()
    {
        // Arrange — the payload as the outbox stored it before the event had a CheckKey.
        BranchRebaseCompleted completed = new(
            MonitoredRepositoryId.From(Guid.Parse("8d1f6c38-2b7a-4f3e-9a51-0c6d2e4b7a19")),
            42,
            new DateTimeOffset(2026, 11, 30, 9, 28, 32, TimeSpan.Zero),
            new BranchRebaseOutcome.Conflict());
        JsonObject payload = JsonSerializer.SerializeToNode(completed, OutboxSerializerOptions.Default)!.AsObject();
        payload.Remove(nameof(BranchRebaseCompleted.CheckKey)).ShouldBeTrue();

        // Act
        BranchRebaseCompleted? read = payload.Deserialize<BranchRebaseCompleted>(OutboxSerializerOptions.Default);

        // Assert
        read.ShouldBe(completed);
    }

    [Theory]
    [InlineData("""{"kind":"sideways"}""")]
    [InlineData("""{"kind":"rebased"}""")]
    [InlineData("""{"kind":"rebased","head_sha":"not-a-sha"}""")]
    [InlineData("""{"kind":"transient"}""")]
    [InlineData("""{}""")]
    [InlineData("\"up_to_date\"")]
    public void AnUnreadablePayload_IsRejected(string json)
    {
        Should.Throw<JsonException>(() => JsonSerializer.Deserialize<BranchRebaseOutcome>(json));
    }

    private static void RoundTrips(BranchRebaseOutcome outcome, string expectedJson)
    {
        // Act
        string json = JsonSerializer.Serialize(outcome);
        BranchRebaseOutcome? read = JsonSerializer.Deserialize<BranchRebaseOutcome>(json);

        // Assert
        json.ShouldBe(expectedJson);
        read.ShouldBe(outcome);
    }
}
