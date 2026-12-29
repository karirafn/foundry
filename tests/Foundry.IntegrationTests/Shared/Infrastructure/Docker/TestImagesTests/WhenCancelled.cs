using Docker.DotNet;
using Docker.DotNet.Models;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker.TestImagesTests;

public sealed class WhenCancelled
{
    [Fact]
    public async Task ItStopsAtOnceWithoutRetrying()
    {
        using CancellationTokenSource cts = new();
        FakeImageOperations images = new()
        {
            OnPull = async (_, _, ct) =>
            {
                await cts.CancelAsync();
                ct.ThrowIfCancellationRequested();
            },
        };

        await Should.ThrowAsync<OperationCanceledException>(
            () => TestImages.EnsureAsync(images, TestImage.Alpine, images.Delay, cts.Token));

        images.Pulls.Count.ShouldBe(1);
        images.Delays.ShouldBeEmpty();
    }
}
