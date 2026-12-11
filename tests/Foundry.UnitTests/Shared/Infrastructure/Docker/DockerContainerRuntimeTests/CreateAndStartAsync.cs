using System.Formats.Tar;
using System.Net;
using System.Text;

using Docker.DotNet;
using Docker.DotNet.Models;

using Foundry.Shared.Infrastructure.Docker;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Infrastructure.Docker.DockerContainerRuntimeTests;
#pragma warning disable CA1707 // underscores in test names

public sealed class CreateAndStartAsync
{
    private static DockerContainerRuntime BuildSut(
        SpyContainerOperations? containerOps = null) =>
        new(
            containerOps ?? new SpyContainerOperations(),
            new NullVolumeOperations(),
            new NullExecOperations());

    [Fact]
    public async Task WhenCalled_ReturnsContainerIdFromCreateResponse()
    {
        // Arrange
        SpyContainerOperations spy = new SpyContainerOperations().WithContainerId("created-abc");
        DockerContainerRuntime sut = BuildSut(spy);
        CreateContainerParameters createParams = new() { Image = "test-image" };

        // Act
        string containerId = await sut.CreateAndStartAsync(createParams, CancellationToken.None);

        // Assert
        containerId.ShouldBe("created-abc");
    }

    [Fact]
    public async Task WhenCalled_PassesCreateParametersToDockerApi()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        CreateContainerParameters createParams = new()
        {
            Image = "test-image:v1",
            Cmd = ["sh", "-c", "echo hello"],
        };

        // Act
        await sut.CreateAndStartAsync(createParams, CancellationToken.None);

        // Assert
        CreateContainerParameters captured = spy.LastCreateParameters.ShouldNotBeNull();
        captured.ShouldBeSameAs(createParams);
    }

    [Fact]
    public async Task WhenCreateThrowsDockerApiException_PropagatesRawException()
    {
        // Arrange
        DockerApiException expected = new(HttpStatusCode.InternalServerError, "image not found");
        SpyContainerOperations spy = new SpyContainerOperations().WithCreateThrowing(expected);
        DockerContainerRuntime sut = BuildSut(spy);
        CreateContainerParameters createParams = new() { Image = "missing-image" };

        // Act & Assert
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            async () => await sut.CreateAndStartAsync(createParams, CancellationToken.None));
        thrown.ShouldBeSameAs(expected);
    }

    [Fact]
    public async Task WhenFilesGiven_UploadsThemAfterCreateAndBeforeStart()
    {
        // Arrange
        SpyContainerOperations spy = new SpyContainerOperations().WithContainerId("c1");
        DockerContainerRuntime sut = BuildSut(spy);

        // Act
        await sut.CreateAndStartAsync(new() { Image = "img" }, CancellationToken.None, [PacketFile("{}")]);

        // Assert
        spy.Calls.ShouldBe(["create:c1", "extract:c1", "start:c1"]);
    }

    [Fact]
    public async Task WhenNoFilesGiven_UploadsNothing()
    {
        // Arrange
        SpyContainerOperations spy = new SpyContainerOperations().WithContainerId("c1");
        DockerContainerRuntime sut = BuildSut(spy);

        // Act
        await sut.CreateAndStartAsync(new() { Image = "img" }, CancellationToken.None, []);

        // Assert
        spy.Calls.ShouldBe(["create:c1", "start:c1"]);
    }

    [Fact]
    public async Task WhenFilesGiven_ExtractsOneTarAtTheirCommonParentWithDirectoriesFirstAndHeaderOwnership()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        ContainerFile[] files =
        [
            new ContainerFile.Regular("/handoff/in/audit/packet.json", "{\"name\":\"Þór ✓\"}", 10001, 10001, 0b110_100_100),
            new ContainerFile.Directory("/handoff/in/audit", 10001, 10001, 0b111_101_101),
            new ContainerFile.Directory("/handoff/in", 10001, 10001, 0b111_101_101),
        ];

        // Act
        await sut.CreateAndStartAsync(new() { Image = "img" }, CancellationToken.None, files);

        // Assert
        spy.LastExtractParameters.ShouldNotBeNull().Path.ShouldBe("/handoff");
        List<(string Name, TarEntryType Type, int Uid, int Gid, UnixFileMode Mode, string? Content)> entries =
            await ReadTarAsync(spy.LastExtractedArchive.ShouldNotBeNull());
        entries.ShouldBe(
        [
            ("in/", TarEntryType.Directory, 10001, 10001, (UnixFileMode)0b111_101_101, null),
            ("in/audit/", TarEntryType.Directory, 10001, 10001, (UnixFileMode)0b111_101_101, null),
            ("in/audit/packet.json", TarEntryType.RegularFile, 10001, 10001, (UnixFileMode)0b110_100_100, "{\"name\":\"Þór ✓\"}"),
        ]);
    }

    [Fact]
    public async Task WhenABinaryFileIsGiven_WritesItsBytesUnchanged()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xFF];

        // Act
        await sut.CreateAndStartAsync(
            new() { Image = "img" },
            CancellationToken.None,
            [new ContainerFile.Bytes("/handoff/in/images/1.png", png, 1000, 1000, 0b110_100_100)]);

        // Assert
        using MemoryStream stream = new(spy.LastExtractedArchive.ShouldNotBeNull());
        await using TarReader reader = new(stream);
        TarEntry entry = (await reader.GetNextEntryAsync(copyData: true, TestContext.Current.CancellationToken)).ShouldNotBeNull();
        using MemoryStream content = new();
        await entry.DataStream.ShouldNotBeNull().CopyToAsync(content, TestContext.Current.CancellationToken);
        content.ToArray().ShouldBe(png);
    }

    [Fact]
    public async Task WhenUploadThrows_RemovesTheCreatedContainerAndRethrows()
    {
        // Arrange
        DockerApiException expected = new(HttpStatusCode.Forbidden, "container rootfs is marked read-only");
        SpyContainerOperations spy = new SpyContainerOperations().WithContainerId("c1").WithExtractThrowing(expected);
        DockerContainerRuntime sut = BuildSut(spy);

        // Act
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            () => sut.CreateAndStartAsync(new() { Image = "img" }, CancellationToken.None, [PacketFile("{}")]));

        // Assert
        thrown.ShouldBeSameAs(expected);
        spy.Calls.ShouldBe(["create:c1", "extract:c1", "remove:c1"]);
    }

    [Fact]
    public async Task WhenStartThrows_RemovesTheCreatedContainerAndRethrows()
    {
        // Arrange
        DockerApiException expected = new(HttpStatusCode.InternalServerError, "OCI runtime create failed");
        SpyContainerOperations spy = new SpyContainerOperations().WithContainerId("c1").WithStartThrowing(expected);
        DockerContainerRuntime sut = BuildSut(spy);

        // Act
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            () => sut.CreateAndStartAsync(new() { Image = "img" }, CancellationToken.None, [PacketFile("{}")]));

        // Assert
        thrown.ShouldBeSameAs(expected);
        spy.Calls.ShouldBe(["create:c1", "extract:c1", "start:c1", "remove:c1"]);
    }

    [Fact]
    public async Task WhenRemovalAfterAFailedStartAlsoThrows_RethrowsTheStartFailure()
    {
        // Arrange
        DockerApiException expected = new(HttpStatusCode.InternalServerError, "OCI runtime create failed");
        SpyContainerOperations spy = new SpyContainerOperations()
            .WithStartThrowing(expected)
            .WithRemoveThrowing(new DockerApiException(HttpStatusCode.InternalServerError, "removal failed"));
        DockerContainerRuntime sut = BuildSut(spy);

        // Act
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            () => sut.CreateAndStartAsync(new() { Image = "img" }, CancellationToken.None));

        // Assert
        thrown.ShouldBeSameAs(expected);
    }

    [Fact]
    public async Task WhenEnvEntryIsExactlyAtTheLimit_CreatesTheContainer()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        CreateContainerParameters createParams = new() { Image = "img", Env = [EnvEntry("BIG", IDockerContainerRuntime.MaxArgStringBytes)] };

        // Act
        await sut.CreateAndStartAsync(createParams, CancellationToken.None);

        // Assert
        spy.LastCreateParameters.ShouldBeSameAs(createParams);
    }

    [Fact]
    public async Task WhenEnvEntryIsOneByteOverTheLimit_ThrowsBadRequestNamingTheKeyAndNotTheValueBeforeCallingDocker()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        string entry = EnvEntry("AUDIT_PACKET", IDockerContainerRuntime.MaxArgStringBytes + 1);
        CreateContainerParameters createParams = new() { Image = "img", Env = ["SHORT=1", entry] };

        // Act
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            () => sut.CreateAndStartAsync(createParams, CancellationToken.None));

        // Assert
        thrown.ShouldSatisfyAllConditions(
            () => thrown.StatusCode.ShouldBe(HttpStatusCode.BadRequest),
            () => thrown.Message.ShouldContain("AUDIT_PACKET"),
            () => thrown.Message.ShouldNotContain("xxxxxxxx"),
            () => spy.Calls.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenEnvEntryIsOverTheLimitOnlyInUtf8Bytes_ThrowsBadRequest()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        // "é" is two UTF-8 bytes: the entry is under the limit in chars but over it in bytes.
        string entry = "K=" + new string('é', IDockerContainerRuntime.MaxArgStringBytes / 2);
        CreateContainerParameters createParams = new() { Image = "img", Env = [entry] };

        // Act
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            () => sut.CreateAndStartAsync(createParams, CancellationToken.None));

        // Assert
        thrown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task WhenCmdItemIsExactlyAtTheLimit_CreatesTheContainer()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        CreateContainerParameters createParams = new() { Image = "img", Cmd = ["sh", Arg(IDockerContainerRuntime.MaxArgStringBytes)] };

        // Act
        await sut.CreateAndStartAsync(createParams, CancellationToken.None);

        // Assert
        spy.LastCreateParameters.ShouldBeSameAs(createParams);
    }

    [Fact]
    public async Task WhenCmdItemIsOneByteOverTheLimit_ThrowsBadRequestNamingItsPositionBeforeCallingDocker()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        CreateContainerParameters createParams = new()
        {
            Image = "img",
            Cmd = ["sh", "-c", Arg(IDockerContainerRuntime.MaxArgStringBytes + 1)],
        };

        // Act
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            () => sut.CreateAndStartAsync(createParams, CancellationToken.None));

        // Assert
        thrown.ShouldSatisfyAllConditions(
            () => thrown.StatusCode.ShouldBe(HttpStatusCode.BadRequest),
            () => thrown.Message.ShouldContain("Cmd[2]"),
            () => thrown.Message.ShouldNotContain("xxxxxxxx"),
            () => spy.Calls.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenEntrypointItemIsExactlyAtTheLimit_CreatesTheContainer()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        CreateContainerParameters createParams = new() { Image = "img", Entrypoint = [Arg(IDockerContainerRuntime.MaxArgStringBytes)] };

        // Act
        await sut.CreateAndStartAsync(createParams, CancellationToken.None);

        // Assert
        spy.LastCreateParameters.ShouldBeSameAs(createParams);
    }

    [Fact]
    public async Task WhenEntrypointItemIsOneByteOverTheLimit_ThrowsBadRequestNamingItsPositionBeforeCallingDocker()
    {
        // Arrange
        SpyContainerOperations spy = new();
        DockerContainerRuntime sut = BuildSut(spy);
        CreateContainerParameters createParams = new()
        {
            Image = "img",
            Entrypoint = ["/bin/sh", Arg(IDockerContainerRuntime.MaxArgStringBytes + 1)],
        };

        // Act
        DockerApiException thrown = await Should.ThrowAsync<DockerApiException>(
            () => sut.CreateAndStartAsync(createParams, CancellationToken.None));

        // Assert
        thrown.ShouldSatisfyAllConditions(
            () => thrown.StatusCode.ShouldBe(HttpStatusCode.BadRequest),
            () => thrown.Message.ShouldContain("Entrypoint[1]"),
            () => thrown.Message.ShouldNotContain("xxxxxxxx"),
            () => spy.Calls.ShouldBeEmpty());
    }

    private static ContainerFile PacketFile(string content) =>
        new ContainerFile.Regular("/handoff/in/audit/packet.json", content, 10001, 10001, 0b110_100_100);

    private static string EnvEntry(string key, int totalBytes) =>
        key + "=" + new string('x', totalBytes - key.Length - 1);

    private static string Arg(int bytes) => new('x', bytes);

    private static async Task<List<(string, TarEntryType, int, int, UnixFileMode, string?)>> ReadTarAsync(byte[] archive)
    {
        List<(string, TarEntryType, int, int, UnixFileMode, string?)> entries = [];
        using MemoryStream stream = new(archive);
        await using TarReader reader = new(stream);
        while (await reader.GetNextEntryAsync(copyData: true) is { } entry)
        {
            string? content = null;
            if (entry.DataStream is { } data)
            {
                using StreamReader text = new(data, Encoding.UTF8);
                content = await text.ReadToEndAsync();
            }

            entries.Add((entry.Name, entry.EntryType, entry.Uid, entry.Gid, entry.Mode, content));
        }

        return entries;
    }
}
