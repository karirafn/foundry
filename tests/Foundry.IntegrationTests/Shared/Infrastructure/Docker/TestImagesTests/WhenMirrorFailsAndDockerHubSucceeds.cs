using Docker.DotNet;
using Docker.DotNet.Models;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker.TestImagesTests;

public sealed class WhenMirrorFailsAndDockerHubSucceeds
{
    private const string Hub = "alpine:3.24";

    [Fact]
    public async Task ItReturnsTheDockerHubReference()
    {
        FakeImageOperations images = new()
        {
            OnPull = (reference, _, _) => reference.StartsWith("public.ecr.aws", StringComparison.Ordinal)
                ? throw new HttpRequestException("mirror down")
                : Task.CompletedTask,
        };

        string reference = await TestImages.EnsureAsync(images, TestImage.Alpine, images.Delay, TestContext.Current.CancellationToken);

        reference.ShouldBe(Hub);
        images.Delays.ShouldBeEmpty();
    }
}
