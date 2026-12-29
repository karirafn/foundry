using Docker.DotNet;
using Docker.DotNet.Models;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker.TestImagesTests;

public sealed class WhenPullReportsAnErrorInItsProgress
{
    private const string Hub = "alpine:3.24";

    [Fact]
    public async Task ItCountsTheErrorAsAFailedPullAndFallsBackToDockerHub()
    {
        FakeImageOperations images = new()
        {
            OnPull = (reference, progress, _) =>
            {
                if (reference.StartsWith("public.ecr.aws", StringComparison.Ordinal))
                {
                    progress.Report(new JSONMessage { Error = new JSONError { Message = "denied" } });
                }

                return Task.CompletedTask;
            },
        };

        string reference = await TestImages.EnsureAsync(images, TestImage.Alpine, images.Delay, TestContext.Current.CancellationToken);

        reference.ShouldBe(Hub);
        images.Pulls.Count.ShouldBe(2);
    }
}
