using System.Text.Json;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Infrastructure.Configurations;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.ReviewValueConvertersTests;

public sealed class SuppliedPipeline
{
    private static readonly CommitSha Commit = CommitSha.From("0123456789abcdef0123456789abcdef01234567");

    private static SuppliedReviewFacts Facts() =>
        SuppliedReviewFacts.Compute(
            PullRequestUrl.From("https://gitlab.example.com/acme/app/-/merge_requests/7"),
            Commit,
            new ReviewPacketFacts([new ChangedPath(ChangeStatus.Modified, "src/a.cs")], patchId: null),
            issueBody: null,
            checksPassed: true);

    [Fact]
    public void WhenStoredAndRead_KeepsEveryJobAndItsLog()
    {
        // Arrange
        PipelineFacts.Read pipeline = new(
            "https://gitlab.example.com/acme/app/-/pipelines/41",
            Commit,
            [
                new PipelineJob("build", "success", "https://gitlab.example.com/acme/app/-/jobs/1", new PipelineJobLog.Excerpt("Build succeeded.\n")),
                new PipelineJob("lint", "success", null, new PipelineJobLog.OmittedByCap()),
                new PipelineJob("test", "failed", null, new PipelineJobLog.Unreadable()),
            ]);

        // Act
        SuppliedReviewFacts read = ReviewValueConverters.DeserializeFacts(
            ReviewValueConverters.SerializeFacts(Facts().WithPipeline(pipeline)));

        // Assert
        read.Pipeline.ShouldBe(pipeline);
    }

    [Fact]
    public void WhenADiscardedLogIsStored_WritesTheDiscardedTokenWithNoExcerpt()
    {
        // Arrange
        PipelineFacts.Read pipeline = new(
            "https://gitlab.example.com/acme/app/-/pipelines/41",
            Commit,
            [new PipelineJob("build", "success", null, new PipelineJobLog.Discarded())]);

        // Act
        string stored = ReviewValueConverters.SerializeFacts(Facts().WithPipeline(pipeline));

        // Assert
        using JsonDocument document = JsonDocument.Parse(stored);
        JsonElement job = document.RootElement.GetProperty("pipeline").GetProperty("jobs")[0];
        job.GetProperty("log").GetString().ShouldBe("discarded");
        job.GetProperty("excerpt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public void WhenADiscardedLogIsStoredAndRead_ReadsItAsDiscarded()
    {
        // Arrange
        PipelineFacts.Read pipeline = new(
            "https://gitlab.example.com/acme/app/-/pipelines/41",
            Commit,
            [new PipelineJob("build", "success", null, new PipelineJobLog.Discarded())]);

        // Act
        SuppliedReviewFacts read = ReviewValueConverters.DeserializeFacts(
            ReviewValueConverters.SerializeFacts(Facts().WithPipeline(pipeline)));

        // Assert
        read.Pipeline.ShouldBeOfType<PipelineFacts.Read>().Jobs.ShouldHaveSingleItem().Log.ShouldBeOfType<PipelineJobLog.Discarded>();
    }

    [Fact]
    public void WhenAnUnreadablePipelineIsStoredAndRead_KeepsItsReason()
    {
        // Arrange
        PipelineFacts.Unreadable pipeline = new("The pull request has no pipeline on its head commit.");

        // Act
        SuppliedReviewFacts read = ReviewValueConverters.DeserializeFacts(
            ReviewValueConverters.SerializeFacts(Facts().WithPipeline(pipeline)));

        // Assert
        read.Pipeline.ShouldBe(pipeline);
    }

    [Fact]
    public void WhenStoredBeforePipelinesWereSupplied_ReadsNoPipeline()
    {
        // Arrange
        const string stored = """
            {"pullRequestUrl":"https://github.com/acme/app/pull/7","reviewedCommit":"0123456789abcdef0123456789abcdef01234567","patchId":null,"paths":[],"criteria":[],"checksPassed":true}
            """;

        // Act
        SuppliedReviewFacts read = ReviewValueConverters.DeserializeFacts(stored);

        // Assert
        read.Pipeline.ShouldBeNull();
    }
}
