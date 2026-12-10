using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Events;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Testing;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Eligibility.RepositoryEligibilityBroadcastHandlerTests;

public sealed class HandleAsync
{
    [Fact]
    public async Task BroadcastsTheRepositoryId()
    {
        // Arrange
        RecordingRepositoryEligibilityBroadcaster broadcaster = new();
        RepositoryEligibilityBroadcastHandler sut = new(broadcaster, NullLogger<RepositoryEligibilityBroadcastHandler>.Instance);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        // Act
        await sut.HandleAsync(new RepositoryEligibilityChanged(repositoryId), CancellationToken.None);

        // Assert
        broadcaster.Changed.ShouldBe([repositoryId]);
    }

    [Fact]
    public async Task WhenTheBroadcastFails_DoesNotThrow()
    {
        // Arrange
        RecordingRepositoryEligibilityBroadcaster broadcaster = new() { ThrowOnSend = new InvalidOperationException("hub down") };
        RepositoryEligibilityBroadcastHandler sut = new(broadcaster, NullLogger<RepositoryEligibilityBroadcastHandler>.Instance);

        // Act
        Func<Task> act = () => sut.HandleAsync(new RepositoryEligibilityChanged(MonitoredRepositoryId.New()), CancellationToken.None);

        // Assert
        await act.ShouldNotThrowAsync();
    }

    [Fact]
    public async Task WhenCancelled_Throws()
    {
        // Arrange
        RecordingRepositoryEligibilityBroadcaster broadcaster = new() { ThrowOnSend = new OperationCanceledException() };
        RepositoryEligibilityBroadcastHandler sut = new(broadcaster, NullLogger<RepositoryEligibilityBroadcastHandler>.Instance);

        // Act
        Func<Task> act = () => sut.HandleAsync(new RepositoryEligibilityChanged(MonitoredRepositoryId.New()), CancellationToken.None);

        // Assert
        await act.ShouldThrowAsync<OperationCanceledException>();
    }
}
