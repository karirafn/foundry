using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;
using Foundry.UnitTests.Fakes.Workers;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.DockerPublisherTests;

public sealed class RestoreAsync
{
    private const string Head = "4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9";
    private const string NewHead = "9a0f1e2d3c4b5a69788796a5b4c3d2e1f0a9b5c1";

    private static readonly RevertedFileRestoreFile Font = new(
        "fonts/a.woff2",
        "5555555555555555555555555555555555555555",
        new string('a', 64),
        "100644",
        restoredBlobId: null);

    private static readonly RestoreRequest Request = new(
        new Uri("https://github.com/owner/repo.git"),
        "token",
        BranchName.From("feat/42-add-font"),
        CommitSha.From(Head),
        new CommitIdentity("Foundry", "1+foundry@users.noreply.github.com"),
        [Font],
        new WorkerResourceLimitsSnapshot(MemoryLimitMb: 2048, CpuLimit: 1.5, PidsLimit: 512));

    private static DockerPublisher BuildSut(FakeDockerContainerRuntime runtime) =>
        new(runtime, NullLogger<DockerPublisher>.Instance);

    [Fact]
    public async Task ARestore_UploadsTheRequestFileToTheContainerAndReadsItsResult()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithContainerId("publisher-1")
            .WithWaitExitCode(0)
            .WithGetAllLogsResult($"2026-12-17T10:00:00.000000000Z FOUNDRY_RESTORE result=pushed head={NewHead} files=1\n");

        // Act
        RestoreOutcome outcome = await BuildSut(runtime).RestoreAsync(Request, CancellationToken.None);

        // Assert
        IReadOnlyList<ContainerFile> files = runtime.LastCreateAndStartFiles.ShouldNotBeNull();
        outcome.ShouldSatisfyAllConditions(
            () => outcome.ShouldBe(new RestoreOutcome.Pushed(CommitSha.From(NewHead), 1)),
            () => runtime.LastCreateAndStartParameters.ShouldNotBeNull().Cmd.ShouldBe(["restore"]),
            () => files.OfType<ContainerFile.Regular>().ShouldHaveSingleItem().Path.ShouldBe("/handoff/in/restore/files.tsv"));
    }

    [Fact]
    public async Task AContainerThatCannotRun_IsAFailedRestore()
    {
        // Arrange
        FakeDockerContainerRuntime runtime = new FakeDockerContainerRuntime()
            .WithCreateAndStartThrowing(new Docker.DotNet.DockerApiException(System.Net.HttpStatusCode.InternalServerError, "daemon down"));

        // Act
        RestoreOutcome outcome = await BuildSut(runtime).RestoreAsync(Request, CancellationToken.None);

        // Assert
        outcome.ShouldBeOfType<RestoreOutcome.Failed>().Detail.ShouldStartWith("The Publisher could not run: ");
    }
}
