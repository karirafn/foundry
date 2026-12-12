using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.PublisherContainerSpecTests;

public sealed class ForAudit
{
    private const int DirectoryMode = 0b111_101_101;
    private const int FileMode = 0b110_100_100;

    [Fact]
    public void AnAuditWithoutATrackRecord_DeclaresTheInputDirectoriesAndThreeFilesOwnedByThePublisher()
    {
        // Arrange
        AuditPrepareRequest request = Request(trackRecordJson: null);

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForAudit(request);

        // Assert
        spec.Files.ShouldBe(
        [
            new ContainerFile.Directory("/handoff/in", 10001, 10001, DirectoryMode),
            new ContainerFile.Directory("/handoff/in/audit", 10001, 10001, DirectoryMode),
            new ContainerFile.Regular("/handoff/in/audit/packet.json", "{\"packet\":1}", 10001, 10001, FileMode),
            new ContainerFile.Regular("/handoff/in/audit/suggestions.json", "[\"s\"]", 10001, 10001, FileMode),
            new ContainerFile.Regular("/handoff/in/audit/repositories.json", "[\"r\"]", 10001, 10001, FileMode),
        ]);
    }

    [Fact]
    public void AnAuditWithATrackRecord_AlsoDeclaresTheTrackRecordFile()
    {
        // Arrange
        AuditPrepareRequest request = Request(trackRecordJson: "{\"track\":2}");

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForAudit(request);

        // Assert
        spec.Files.ShouldBe(
        [
            new ContainerFile.Directory("/handoff/in", 10001, 10001, DirectoryMode),
            new ContainerFile.Directory("/handoff/in/audit", 10001, 10001, DirectoryMode),
            new ContainerFile.Regular("/handoff/in/audit/packet.json", "{\"packet\":1}", 10001, 10001, FileMode),
            new ContainerFile.Regular("/handoff/in/audit/suggestions.json", "[\"s\"]", 10001, 10001, FileMode),
            new ContainerFile.Regular("/handoff/in/audit/repositories.json", "[\"r\"]", 10001, 10001, FileMode),
            new ContainerFile.Regular("/handoff/in/audit/track-record.json", "{\"track\":2}", 10001, 10001, FileMode),
        ]);
    }

    [Fact]
    public void AnAuditWithFrictionNotes_AlsoDeclaresTheFrictionFile()
    {
        // Arrange
        AuditPrepareRequest request = Request(trackRecordJson: null, frictionJson: "{\"groups\":[]}");

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForAudit(request);

        // Assert
        spec.Files.ShouldBe(
        [
            new ContainerFile.Directory("/handoff/in", 10001, 10001, DirectoryMode),
            new ContainerFile.Directory("/handoff/in/audit", 10001, 10001, DirectoryMode),
            new ContainerFile.Regular("/handoff/in/audit/packet.json", "{\"packet\":1}", 10001, 10001, FileMode),
            new ContainerFile.Regular("/handoff/in/audit/suggestions.json", "[\"s\"]", 10001, 10001, FileMode),
            new ContainerFile.Regular("/handoff/in/audit/repositories.json", "[\"r\"]", 10001, 10001, FileMode),
            new ContainerFile.Regular("/handoff/in/audit/friction.json", "{\"groups\":[]}", 10001, 10001, FileMode),
        ]);
    }

    [Fact]
    public void AnAudit_SetsNoAuditInputEnvironmentVariable()
    {
        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForAudit(Request(trackRecordJson: "{\"track\":2}"));

        // Assert
        spec.EnvironmentVariables.Keys.ShouldNotContain(key => key.StartsWith("AUDIT_", StringComparison.Ordinal));
    }

    [Fact]
    public void AnAuditWithASource_SetsTheSourceVariablesAndRunsAuditMode()
    {
        // Arrange
        AuditSourceRequest source = new(
            new Uri("https://github.com/owner/foundry.git"),
            "token",
            CommitSha.From("5555555555555555555555555555555555555555"));

        // Act
        WorkerContainerSpec spec = PublisherContainerSpec.ForAudit(Request(trackRecordJson: null) with { Source = source });

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables["SOURCE_COMMIT"].ShouldBe("5555555555555555555555555555555555555555"),
            () => spec.EnvironmentVariables["CLONE_URL"].ShouldBe("https://github.com/owner/foundry.git"),
            () => spec.Command.ShouldBe(["audit"]));
    }

    private static AuditPrepareRequest Request(string? trackRecordJson, string? frictionJson = null) =>
        new(
            WorkerRunId.New(),
            "{\"packet\":1}",
            "[\"s\"]",
            "[\"r\"]",
            trackRecordJson,
            frictionJson,
            Source: null,
            new WorkerResourceLimitsSnapshot(2048, 2, 512));
}
