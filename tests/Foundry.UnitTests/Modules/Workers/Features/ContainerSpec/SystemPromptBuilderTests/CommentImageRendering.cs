using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.SystemPromptBuilderTests;

public sealed class CommentImageRendering
{
    private const string Principles = "Engineering principles.";
    private const string Template = "You are implementing GitHub issue #{issueNumber}.\n\n{issueContent}";
    private const string RestrictedTemplate = "You are reviewing GitHub issue #{issueNumber}.\n\n{issueContent}";
    private const string Shot = "https://github.com/user-attachments/assets/aa11";
    private const string Elsewhere = "https://example.com/b.png";
    private static readonly IssueContent Issue = new("Fix layout", "The form overflows.", [], SpecHashFixtures.Any);
    private static readonly DateTimeOffset At = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private static readonly ReviewComment ImageComment = new($"The button overflows: ![shot]({Shot})", "src/Form.html", 4);

    private static readonly CommentImages Fetched = CommentImages.From(
        [new ReviewImageDownload.Downloaded(Shot, ReviewImageFormat.Png, new byte[] { 1 })],
        CommentImages.RevisionDirectory);

    private static DispatchContext.Revision Revision(params ReviewComment[] comments) =>
        new("feat/1-fix", "https://github.com/owner/repo/pull/2", new RevisionTrigger.ReviewFeedback(comments, 0, null));

    private static string Build(DispatchContext context, CommentImages images, params Clarification[] log) =>
        SystemPromptBuilder.Build(
            Principles,
            1,
            Template,
            context,
            Issue,
            timeoutMinutes: 120,
            toolchain: ToolchainFixtures.With(docker: false, csharpLs: false),
            clarifications: log,
            commentImages: images).ShouldBeOfType<Result<string>.Success>().Value;

    [Fact]
    public void ARevisionCommentWithAFetchedImage_NamesTheLocalPathBesideTheComment()
    {
        // Act
        string prompt = Build(Revision(ImageComment), Fetched);

        // Assert
        prompt.ShouldContain(
            $"- src/Form.html:4 — The button overflows: ![shot]({Shot})\n  Image: /handoff/in/images/1.png (from {Shot})\n");
    }

    [Fact]
    public void ARevisionCommentWhoseImageFailed_SaysItCouldNotBeFetched()
    {
        // Arrange
        CommentImages failed = CommentImages.From(
            [new ReviewImageDownload.Failed(Shot, "the provider answered HTTP 404")],
            CommentImages.RevisionDirectory);

        // Act
        string prompt = Build(Revision(ImageComment), failed);

        // Assert
        prompt.ShouldContain($"\n  Image {Shot} could not be fetched: the provider answered HTTP 404\n");
    }

    [Fact]
    public void AnImageOffTheProvider_SaysItWasNotFetched()
    {
        // Arrange
        CommentImages images = CommentImages.From([new ReviewImageDownload.NotAnUpload(Elsewhere)], CommentImages.RevisionDirectory);

        // Act
        string prompt = Build(Revision(new ReviewComment($"See <img src=\"{Elsewhere}\">")), images);

        // Assert
        prompt.ShouldContain($"\n  Image {Elsewhere} not fetched: not an upload on this repository's provider\n");
    }

    [Fact]
    public void ARequestedRoundCommentWithAFetchedImage_NamesTheLocalPathAfterItsBody()
    {
        // Arrange
        CommentImages images = CommentImages.From(
            [new ReviewImageDownload.Downloaded(Shot, ReviewImageFormat.Webp, new byte[] { 1 })],
            CommentImages.ReviewDirectory);

        // Act
        string prompt = SystemPromptBuilder.BuildRestricted(
            Principles,
            1,
            RestrictedTemplate,
            Issue,
            ToolchainFixtures.With(csharpLs: false),
            [Clarification.Request([ImageComment], 0, At)],
            commentImages: images).ShouldBeOfType<Result<string>.Success>().Value;

        // Assert
        prompt.ShouldContain(
            $"On src/Form.html:4:\nThe button overflows: ![shot]({Shot})\nImage: /handoff/in/review/images/1.webp (from {Shot})</review-comments>");
    }

    [Fact]
    public void WithoutImages_RendersTheCommentAlone()
    {
        // Act
        string prompt = Build(Revision(ImageComment), CommentImages.None);

        // Assert
        prompt.ShouldNotContain("Image");
    }
}
