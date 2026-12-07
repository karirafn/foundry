using Docker.DotNet.Models;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.DockerPublisherTests;

public sealed class PublishAsync
{
    private const string Head = "3333333333333333333333333333333333333333";

    private readonly WorkerRunId _runId = WorkerRunId.New();
    private readonly IssueId _issueId = new(Guid.NewGuid());

    private static DockerPublisher BuildSut(FakeDockerContainerRuntime runtime) =>
        new(runtime, NullLogger<DockerPublisher>.Instance);

    private static FakeDockerContainerRuntime Published() =>
        new FakeDockerContainerRuntime()
            .WithContainerId("publisher-1")
            .WithWaitExitCode(0)
            .WithGetAllLogsResult($"FOUNDRY_PUBLISH result=published head={Head} commits=1\n");

    private PublishRequest Request() =>
        new(
            _runId,
            _issueId,
            new Uri("https://github.com/owner/repo.git"),
            "ghp_publisher_token",
            BranchName.From("feat/42-add-retry"),
            new RunBase(CommitSha.From("1111111111111111111111111111111111111111"), RunBranchHead: null),
            new CommitIdentity("Foundry", "1+foundry@users.noreply.github.com"),
            new WorkerResourceLimitsSnapshot(MemoryLimitMb: 2048, CpuLimit: 1.5, PidsLimit: 512),
            []);

    [Fact]
    public async Task ARunListingScreenshots_CreatesTheIssuesScreenshotVolumeLabelledWithTheIssueIdOnly()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = Published();
        PublishRequest request = Request() with
        {
            Screenshots = ScreenshotUploads.For(
                new WorkerProvider.GitHub(),
                "https://api.github.com/repos/owner/repo/issues",
                [ListedScreenshot.TryCreate("after.png", "After")!]),
        };

        // Act
        await BuildSut(runtime).PublishAsync(request, CancellationToken.None);

        // Assert
        VolumesCreateParameters volume = runtime.LastCreateVolumeParameters.ShouldNotBeNull();
        volume.ShouldSatisfyAllConditions(
            () => volume.Name.ShouldBe($"foundry-screenshots-{_issueId.Value}"),
            () => volume.Labels.ShouldBe(
                new Dictionary<string, string>
                {
                    ["foundry.managed"] = "true",
                    ["foundry.issue-id"] = _issueId.Value.ToString(),
                },
                ignoreOrder: true));
    }

    [Fact]
    public async Task ARunListingNoScreenshots_CreatesNoVolume()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = Published();

        // Act
        await BuildSut(runtime).PublishAsync(Request(), CancellationToken.None);

        // Assert
        runtime.LastCreateVolumeParameters.ShouldBeNull();
    }
}
