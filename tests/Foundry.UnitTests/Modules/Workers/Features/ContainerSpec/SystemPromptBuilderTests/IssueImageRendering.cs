using System.Text;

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

public sealed class IssueImageRendering
{
    private const string Principles = "Engineering principles.";
    private const string Template = "You are implementing GitHub issue #{issueNumber}.\n\n{issueContent}";
    private const string RestrictedTemplate = "You are reviewing GitHub issue #{issueNumber}.\n\n{issueContent}";
    private const string Shot = "https://github.com/user-attachments/assets/aa11";
    private const string Elsewhere = "https://example.com/b.png";
    private static readonly IssueContent Issue = new("Fix layout", "The form overflows.", [], SpecHashFixtures.Any);
    private static readonly DateTimeOffset At = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private static readonly ReviewComment ImageComment = new($"The button overflows: ![shot]({Shot})", "src/Form.html", 4);

    private static readonly IssueImages Fetched = IssueImages.From(
        [new IssueImageDownload.Downloaded(Shot, IssueImageFormat.Png, new byte[] { 1 })],
        IssueImages.RevisionDirectory);

    private static DispatchContext.Revision Revision(params ReviewComment[] comments) =>
        new("feat/1-fix", "https://github.com/owner/repo/pull/2", new RevisionTrigger.ReviewFeedback(comments, 0, null));

    private static string Build(DispatchContext context, IssueImages images, params Clarification[] log) =>
        SystemPromptBuilder.Build(
            Principles,
            1,
            Template,
            context,
            Issue,
            timeoutMinutes: 120,
            toolchain: ToolchainFixtures.With(docker: false, csharpLs: false), defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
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
        IssueImages failed = IssueImages.From(
            [new IssueImageDownload.Failed(Shot, "the provider answered HTTP 404")],
            IssueImages.RevisionDirectory);

        // Act
        string prompt = Build(Revision(ImageComment), failed);

        // Assert
        prompt.ShouldContain($"\n  Image {Shot} could not be fetched: the provider answered HTTP 404\n");
    }

    [Fact]
    public void AnImageOffTheProvider_SaysItWasNotFetched()
    {
        // Arrange
        IssueImages images = IssueImages.From([new IssueImageDownload.NotAnUpload(Elsewhere)], IssueImages.RevisionDirectory);

        // Act
        string prompt = Build(Revision(new ReviewComment($"See <img src=\"{Elsewhere}\">")), images);

        // Assert
        prompt.ShouldContain($"\n  Image {Elsewhere} not fetched: not an upload on this repository's provider\n");
    }

    [Fact]
    public void ARequestedRoundCommentWithAFetchedImage_NamesTheLocalPathAfterItsBody()
    {
        // Arrange
        IssueImages images = IssueImages.From(
            [new IssueImageDownload.Downloaded(Shot, IssueImageFormat.Webp, new byte[] { 1 })],
            IssueImages.ReviewDirectory);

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
        string prompt = Build(Revision(ImageComment), IssueImages.None);

        // Assert
        prompt.ShouldNotContain("Image");
    }

    private const string Second = "https://github.com/user-attachments/assets/bb22";

    private static readonly IssueImages BothFetched = IssueImages.From(
        [
            new IssueImageDownload.Downloaded(Shot, IssueImageFormat.Png, new byte[] { 1 }),
            new IssueImageDownload.Downloaded(Second, IssueImageFormat.Png, new byte[] { 2 }),
        ],
        IssueImages.RevisionDirectory);

    private static readonly DispatchContext Fresh = new DispatchContext.Fresh("feat/1-fix");

    private static string BuildFor(
        IssueContent issue,
        IssueImages images,
        TrackerContext? trackerContext = null,
        IReadOnlyList<Clarification>? log = null) =>
        SystemPromptBuilder.Build(
            Principles,
            1,
            Template,
            Fresh,
            issue,
            timeoutMinutes: 120,
            toolchain: ToolchainFixtures.With(docker: false, csharpLs: false),
            defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
            clarifications: log,
            trackerContext: trackerContext,
            commentImages: images).ShouldBeOfType<Result<string>.Success>().Value;

    private static string BuildRestrictedFor(
        IssueContent issue,
        IssueImages images,
        TrackerContext? trackerContext = null,
        IReadOnlyList<Clarification>? log = null) =>
        SystemPromptBuilder.BuildRestricted(
            Principles,
            1,
            RestrictedTemplate,
            issue,
            ToolchainFixtures.With(csharpLs: false),
            log,
            trackerContext,
            commentImages: images).ShouldBeOfType<Result<string>.Success>().Value;

    private static IssueContent IssueWithBody(string body, params IssueContentComment[] comments) =>
        new("Fix layout", body, comments, SpecHashFixtures.Any);

    private static IssueContentComment Comment(long id, string body) => new(id, "bob", body, At.AddMinutes(id));

    private static TrackerContext WithReferenced(params ReferencedIssue[] issues) => new(issues, [], false, []);

    private static ReferencedIssue Referenced(int number, string body) =>
        new(number, IssueRelation.Mention, $"Referenced {number}", true, [], ClosingMergeRequestState.None, body);

    [Fact]
    public void AnIssueBodyWithAFetchedImage_EndsTheIssueBodyWithItsLine()
    {
        // Act
        string prompt = BuildFor(IssueWithBody($"It overflows: ![shot]({Shot})"), Fetched);

        // Assert
        prompt.ShouldContain(
            $"<issue-body>\nIt overflows: ![shot]({Shot})\nImage: /handoff/in/images/1.png (from {Shot})\n</issue-body>");
    }

    [Fact]
    public void ARestrictedRunsIssueBodyWithAFetchedImage_EndsTheIssueBodyWithItsLine()
    {
        // Act
        string prompt = BuildRestrictedFor(IssueWithBody($"It overflows: ![shot]({Shot})"), Fetched);

        // Assert
        prompt.ShouldContain(
            $"<issue-body>\nIt overflows: ![shot]({Shot})\nImage: /handoff/in/images/1.png (from {Shot})\n</issue-body>");
    }

    [Fact]
    public void ARestrictedRunsIssueBodyCutForSize_HasLinesOnlyForLinksInTheKeptText()
    {
        // Arrange
        string body = $"![first]({Shot})\n" + new string('x', SystemPromptBuilder.MaxSystemPromptBytes) + $"\n![second]({Second})";

        // Act
        string prompt = BuildRestrictedFor(IssueWithBody(body), BothFetched);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain($"[truncated]\nImage: /handoff/in/images/1.png (from {Shot})\n</issue-body>"),
            () => prompt.ShouldNotContain(Second),
            () => Encoding.UTF8.GetByteCount(prompt).ShouldBeLessThan(SystemPromptBuilder.MaxSystemPromptBytes));
    }

    [Fact]
    public void AThreadCommentWithAFetchedImage_EndsThatCommentWithItsLine()
    {
        // Act
        string prompt = BuildFor(IssueWithBody("Body.", Comment(5, $"Here: <img src=\"{Shot}\">")), Fetched);

        // Assert
        prompt.ShouldContain(
            $"Here: &lt;img src=\"{Shot}\"&gt;\nImage: /handoff/in/images/1.png (from {Shot})\n</issue-comment>");
    }

    [Fact]
    public void AThreadCommentShedForSize_ShedsItsImageLineWithIt()
    {
        // Arrange
        IssueContent issue = IssueWithBody(
            "Body.",
            Comment(1, $"Old: ![shot]({Shot}) " + new string('o', SystemPromptBuilder.MaxSystemPromptBytes / 2)),
            Comment(2, new string('y', SystemPromptBuilder.MaxSystemPromptBytes / 2)));

        // Act
        string prompt = BuildFor(issue, Fetched);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("1 earlier comment(s) were omitted"),
            () => prompt.ShouldNotContain("Image:"));
    }

    [Fact]
    public void AnAnsweredRoundWithAFetchedImage_FollowsTheRoundsInputWithItsLine()
    {
        // Arrange
        Clarification answered = Clarification
            .Ask([new InputQuestion.Legacy("Which layout?", "Two exist.", null)], At, WorkerRunId.New())
            .Answer(ClarificationInput.FromComments($"Like this: ![shot]({Shot})"), At.AddHours(1));

        // Act
        string prompt = BuildFor(Issue, Fetched, log: [answered]);

        // Assert
        prompt.ShouldContain(
            $"<input>Like this: ![shot]({Shot})\nImage: /handoff/in/images/1.png (from {Shot})</input>");
    }

    [Fact]
    public void AReferencedIssueBodyWithAFetchedImage_EndsThatBodyWithItsLine()
    {
        // Act
        string prompt = BuildFor(Issue, Fetched, WithReferenced(Referenced(9, $"Target: ![shot]({Shot})")));

        // Assert
        prompt.ShouldContain(
            $"<body>\nTarget: ![shot]({Shot})\nImage: /handoff/in/images/1.png (from {Shot})\n</body>");
    }

    [Fact]
    public void AReferencedIssueBodyShedForSize_ShedsItsImageLineWithIt()
    {
        // Arrange
        // The issue body outranks the Tracker Context, so a body cut to fit leaves the referenced bodies no room.
        IssueContent issue = IssueWithBody(new string('z', SystemPromptBuilder.MaxSystemPromptBytes));

        // Act
        string prompt = BuildRestrictedFor(issue, Fetched, WithReferenced(Referenced(9, $"Target: ![shot]({Shot})")));

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain("Note: the bodies of"),
            () => prompt.ShouldNotContain("Image:"));
    }

    [Fact]
    public void OneLinkInTwoTexts_GivesEachTextItsLine()
    {
        // Act
        string prompt = BuildFor(IssueWithBody($"Body ![shot]({Shot})", Comment(3, $"Same ![shot]({Shot})")), Fetched);

        // Assert
        prompt.Split($"Image: /handoff/in/images/1.png (from {Shot})").Length.ShouldBe(3);
    }
}
