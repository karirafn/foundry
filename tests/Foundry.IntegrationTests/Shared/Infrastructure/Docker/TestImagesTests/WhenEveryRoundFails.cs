using Docker.DotNet;
using Docker.DotNet.Models;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker.TestImagesTests;

public sealed class WhenEveryRoundFails
{
    private const string Mirror = "public.ecr.aws/docker/library/alpine:3.24";
    private const string Hub = "alpine:3.24";

    [Fact]
    public async Task ItThrowsAfterThreeRoundsNamingBothReferencesWithTheLastError()
    {
        int calls = 0;
        FakeImageOperations images = new()
        {
            OnPull = (_, _, _) => throw new IOException($"boom {++calls}"),
        };

        InvalidOperationException ex = await Should.ThrowAsync<InvalidOperationException>(
            () => TestImages.EnsureAsync(images, TestImage.Alpine, images.Delay, TestContext.Current.CancellationToken));

        ex.Message.ShouldContain(Mirror);
        ex.Message.ShouldContain(Hub);
        ex.InnerException.ShouldBeOfType<IOException>().Message.ShouldBe("boom 6");
        images.Pulls.Count.ShouldBe(6);
        images.Delays.Count.ShouldBe(2);
    }
}
