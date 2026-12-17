using Foundry.Modules.Workers.Features.Runs;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.ProviderUrlsTests;

public sealed class FileUrl
{
    private static readonly CommitSha Sha = CommitSha.From("3333333333333333333333333333333333333333");

    [Fact]
    public void ForAGitHubPullRequest_IsTheFileAtTheCommitInItsRepository()
    {
        // Act
        string? url = ProviderUrls.FileUrl("https://github.com/acme/widgets/pull/7", Sha, "assets/logo.png");

        // Assert
        url.ShouldBe($"https://github.com/acme/widgets/blob/{Sha.Value}/assets/logo.png");
    }

    [Fact]
    public void ForAGitLabMergeRequest_IsTheFileAtTheCommitInItsProject()
    {
        // Act
        string? url = ProviderUrls.FileUrl("https://gitlab.example.com/group/sub/widgets/-/merge_requests/7", Sha, "assets/logo.png");

        // Assert
        url.ShouldBe($"https://gitlab.example.com/group/sub/widgets/-/blob/{Sha.Value}/assets/logo.png");
    }

    [Fact]
    public void ForAPathWithASpaceAndReservedCharacters_EncodesEachSegmentAndKeepsTheSlashes()
    {
        // Act
        string? url = ProviderUrls.FileUrl("https://github.com/acme/widgets/pull/7", Sha, "fonts/Archivo latin#1?.woff2");

        // Assert
        url.ShouldBe($"https://github.com/acme/widgets/blob/{Sha.Value}/fonts/Archivo%20latin%231%3F.woff2");
    }

    [Fact]
    public void WithoutAPullRequest_IsNull()
    {
        // Act
        string? url = ProviderUrls.FileUrl(pullRequestUrl: null, Sha, "assets/logo.png");

        // Assert
        url.ShouldBeNull();
    }
}
