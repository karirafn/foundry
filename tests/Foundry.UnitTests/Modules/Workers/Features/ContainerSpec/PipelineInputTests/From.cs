using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.PipelineInputTests;

public sealed class From
{
    private const string PipelineUrl = "https://github.com/acme/app/pull/7/checks";
    private static readonly CommitSha Commit = CommitSha.From("0123456789abcdef0123456789abcdef01234567");

    private static readonly PipelineFacts.Read Pipeline = new(
        PipelineUrl,
        Commit,
        [
            new PipelineJob("Build & Test (ubuntu)", "success", "https://github.com/acme/app/actions/runs/1/job/2", new PipelineJobLog.Excerpt("\u001b[32mok\u001b[0m\r\nPassed: 812\r\n")),
            new PipelineJob("lint", "success", null, new PipelineJobLog.OmittedByCap()),
        ]);

    private static string ContentOf(PipelineInput input, string path) =>
        input.Files.OfType<ContainerFile.Regular>().Single(file => file.Path == path).Content;

    [Fact]
    public void WhenThePipelineWasRead_WritesOneExcerptFilePerReadLogAsPlainText()
    {
        // Act
        PipelineInput input = PipelineInput.From(Pipeline, PipelineInput.RevisionDirectory);

        // Assert
        input.ShouldSatisfyAllConditions(
            () => input.Files.OfType<ContainerFile.Directory>().ShouldHaveSingleItem().Path.ShouldBe("/handoff/in/pipeline"),
            () => ContentOf(input, "/handoff/in/pipeline/1-build-test-ubuntu.log").ShouldBe("ok\nPassed: 812\n"),
            () => input.Files.Count.ShouldBe(3));
    }

    [Fact]
    public void WhenThePipelineWasRead_TheManifestHoldsTheUrlTheCommitAndEveryJob()
    {
        // Act
        PipelineInput input = PipelineInput.From(Pipeline, PipelineInput.ReviewDirectory);

        // Assert
        JsonNode manifest = JsonNode.Parse(ContentOf(input, "/handoff/in/review/pipeline/pipeline.json"))!;
        JsonArray jobs = manifest["jobs"]!.AsArray();
        manifest.ShouldSatisfyAllConditions(
            () => manifest["url"]!.GetValue<string>().ShouldBe(PipelineUrl),
            () => manifest["commit"]!.GetValue<string>().ShouldBe(Commit.Value),
            () => jobs.Count.ShouldBe(2),
            () => jobs[0]!["name"]!.GetValue<string>().ShouldBe("Build & Test (ubuntu)"),
            () => jobs[0]!["status"]!.GetValue<string>().ShouldBe("success"),
            () => jobs[0]!["excerptFile"]!.GetValue<string>().ShouldBe("/handoff/in/review/pipeline/1-build-test-ubuntu.log"),
            () => jobs[1]!["excerptFile"].ShouldBeNull(),
            () => jobs[1]!["excerpt"]!.GetValue<string>().ShouldBe("omitted: cap of 20 reached"));
    }

    [Fact]
    public void WhenThePipelineCouldNotBeRead_WritesNoFiles()
    {
        // Act
        PipelineInput input = PipelineInput.From(new PipelineFacts.Unreadable("no pipeline"), PipelineInput.ReviewDirectory);

        // Assert
        input.Files.ShouldBeEmpty();
    }
}
