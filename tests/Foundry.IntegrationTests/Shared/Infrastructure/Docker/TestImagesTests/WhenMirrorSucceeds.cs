using Docker.DotNet;
using Docker.DotNet.Models;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker.TestImagesTests;

public sealed class WhenMirrorSucceeds
{
    private const string Mirror = "public.ecr.aws/docker/library/alpine:3.24";

    [Fact]
    public async Task ItReturnsTheMirrorReferenceAndNeverTouchesDockerHub()
    {
        FakeImageOperations images = new();

        string reference = await TestImages.EnsureAsync(images, TestImage.Alpine, images.Delay, TestContext.Current.CancellationToken);

        reference.ShouldBe(Mirror);
        images.Pulls.ShouldBe(["public.ecr.aws/docker/library/alpine:3.24"]);
    }
}
