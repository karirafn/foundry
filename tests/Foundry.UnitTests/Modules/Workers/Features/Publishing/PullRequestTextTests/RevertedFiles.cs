using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.PullRequestTextTests;

public sealed class RevertedFiles
{
    private static readonly PullRequestDescription Description = Descriptions.Create();

    private static readonly RevertedFile[] Reverted =
    [
        new("assets/demo.mp4", RevertedFileReason.Oversized, 50_540_134),
        new("tools/protoc.exe", RevertedFileReason.Binary, 940),
    ];

    private const string Section = """
        <details><summary>Reverted files (2)</summary>

        - `assets/demo.mp4`: too large (48.2 MB)
        - `tools/protoc.exe`: binary (940 B)

        </details>
        """;

    [Fact]
    public void WhenFilesWereReverted_ThePullRequestBodyListsThemCollapsedBeforeTheClosesLine()
    {
        // Act
        PullRequestText text = PullRequestText.Build(PullRequestKind.Feature, null, Description, "Demo", 42, [], Reverted, []);

        // Assert
        text.Body.ShouldEndWith($"- dotnet test: 12 passed.\n\n{Section}\n\nCloses #42");
    }

    [Fact]
    public void WhenFilesWereReverted_TheSummaryCommentListsThemCollapsed()
    {
        // Act
        string comment = PullRequestText.SummaryComment(null, Description, [], Reverted, []);

        // Assert
        comment.ShouldEndWith($"- dotnet test: 12 passed.\n\n{Section}");
    }

    private const string IdentifiedSha256 = "7777777777777777777777777777777777777777777777777777777777777777";

    private static readonly RevertedFile Identified = new(
        "fonts/Archivo latin.woff2",
        RevertedFileReason.Binary,
        88_120,
        new RevertedFileIdentity(
            "5555555555555555555555555555555555555555",
            IdentifiedSha256,
            "100644",
            restoredBlobId: null,
            CommitSha.From("3333333333333333333333333333333333333333")));

    [Fact]
    public void WhenAFileHasItsIdentityAndThePullRequestIsKnown_TheSummaryCommentListsItsSha256AndALinkToIt()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null, Description, [], [Identified], [], pullRequestUrl: "https://github.com/acme/widgets/pull/7");

        // Assert
        comment.ShouldContain(
            $"\n- `fonts/Archivo latin.woff2`: binary (86.1 KB), sha256 `{IdentifiedSha256}`, "
            + "[view file](https://github.com/acme/widgets/blob/3333333333333333333333333333333333333333/fonts/Archivo%20latin.woff2)\n");
    }

    [Fact]
    public void WhenAFileHasItsIdentityAndThePullRequestIsKnown_TheReplacedBodyListsItsSha256AndALinkToIt()
    {
        // Act
        PullRequestText text = PullRequestText.Build(
            PullRequestKind.Feature,
            null,
            Description,
            "Demo",
            42,
            [],
            [Identified],
            [],
            pullRequestUrl: "https://gitlab.example.com/acme/widgets/-/merge_requests/7");

        // Assert
        text.Body.ShouldContain(
            $"\n- `fonts/Archivo latin.woff2`: binary (86.1 KB), sha256 `{IdentifiedSha256}`, "
            + "[view file](https://gitlab.example.com/acme/widgets/-/blob/3333333333333333333333333333333333333333/fonts/Archivo%20latin.woff2)\n");
    }

    [Fact]
    public void WhenAFileHasItsIdentityButNoPullRequestExistsYet_TheBodyListsItsSha256WithoutALink()
    {
        // Act
        PullRequestText text = PullRequestText.Build(PullRequestKind.Feature, null, Description, "Demo", 42, [], [Identified], []);

        // Assert
        text.Body.ShouldContain($"\n- `fonts/Archivo latin.woff2`: binary (86.1 KB), sha256 `{IdentifiedSha256}`\n");
    }

    [Fact]
    public void WhenAFileHasNoIdentity_ItIsListedWithoutASha256OrLinkEvenWithAPullRequest()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null, Description, [], Reverted, [], pullRequestUrl: "https://github.com/acme/widgets/pull/7");

        // Assert
        comment.ShouldEndWith($"- dotnet test: 12 passed.\n\n{Section}");
    }

    [Fact]
    public void WhenNoFilesWereReverted_TheBodyHasNoRevertedSection()
    {
        // Act
        string comment = PullRequestText.SummaryComment(null, Description, [], [], []);

        // Assert
        comment.ShouldNotContain("Reverted files");
    }

    [Fact]
    public void APathHoldingABacktick_StaysOneCodeSpan()
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Description,
            [],
            [new RevertedFile("odd`name.bin", RevertedFileReason.Binary, 1024)],
            []);

        // Assert
        comment.ShouldContain("\n- ``odd`name.bin``: binary (1 KB)\n");
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(12_697, "12.4 KB")]
    [InlineData(3_250_585, "3.1 MB")]
    [InlineData(5_368_709_120, "5 GB")]
    public void TheSizeIsReadable(long sizeBytes, string expected)
    {
        // Act
        string comment = PullRequestText.SummaryComment(
            null,
            Description,
            [],
            [new RevertedFile("f.bin", RevertedFileReason.Binary, sizeBytes)],
            []);

        // Assert
        comment.ShouldContain($"\n- `f.bin`: binary ({expected})\n");
    }
}
