using Docker.DotNet;
using Docker.DotNet.Models;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker.TestImagesTests;

public sealed class WhenImageIsPresent
{
    private const string Hub = "alpine:3.24";

    [Fact]
    public async Task ItReturnsThePresentReferenceAndPullsNothing()
    {
        FakeImageOperations images = new();
        images.Present.Add(Hub);

        string reference = await TestImages.EnsureAsync(images, TestImage.Alpine, images.Delay, TestContext.Current.CancellationToken);

        reference.ShouldBe(Hub);
        images.Pulls.ShouldBeEmpty();
    }
}
