using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.IssueImages;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitHubIssueProviderTests;

public sealed class ResolveIssueImage
{
    private const string Token = "account-token";

    private static RepositorySlug Slug => RepositorySlug.Create("owner/repo").ValueOrThrow();

    private static GitHubIssueProvider BuildSut(string apiBaseUrl)
    {
        HttpClient httpClient = new(new FakeHandler(System.Net.HttpStatusCode.OK, "{}"));
        GitHubHttpClient gitHubHttpClient = new(httpClient, NullLogger<GitHubHttpClient>.Instance, new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))), new InMemoryProviderRateBudget(), TimeProvider.System);
        return new GitHubIssueProvider(
            gitHubHttpClient, new GitHubJobLogClient(httpClient), new ActionableFeedbackPolicy(TimeProvider.System), WriteAccessFilters.Create(), WriteAccessFilters.CreateTextAcceptance(), Token, new Uri(apiBaseUrl));
    }

    [Theory]
    [InlineData("https://api.github.com", "https://github.com/user-attachments/assets/0b7c5f0e-1d2a-4c4b-9a0e-5f1d2c3b4a59")]
    [InlineData("https://api.github.com", "https://github.com/owner/repo/assets/12345/0b7c5f0e-1d2a-4c4b-9a0e-5f1d2c3b4a59")]
    [InlineData("https://ghe.example.com/api/v3/", "https://ghe.example.com/user-attachments/assets/0b7c5f0e")]
    public void WhenTheLinkIsAnUploadOnTheProviderHost_SendsTheTokenToIt(string apiBaseUrl, string link)
    {
        // Act
        IssueImageRequest? request = BuildSut(apiBaseUrl).ResolveIssueImage(Slug, link);

        // Assert
        request.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => request.Url.AbsoluteUri.ShouldBe(link),
            () => request.Credential.ShouldBe(new IssueImageCredential("Authorization", $"Bearer {Token}")));
    }

    [Fact]
    public void WhenTheLinkIsAPrivateUserImage_FetchesItWithoutTheToken()
    {
        // Arrange
        const string link = "https://private-user-images.githubusercontent.com/1/2-3.png?jwt=signed";

        // Act
        IssueImageRequest? request = BuildSut("https://api.github.com").ResolveIssueImage(Slug, link);

        // Assert
        request.ShouldNotBeNull().Credential.ShouldBeNull();
    }

    [Theory]
    [InlineData("https://example.com/shot.png")]
    [InlineData("https://github.com/other/repo/assets/12345/0b7c5f0e")]
    [InlineData("https://github.com/owner/repo/blob/main/shot.png")]
    [InlineData("http://github.com/user-attachments/assets/0b7c5f0e")]
    [InlineData("https://github.com.evil.example/user-attachments/assets/0b7c5f0e")]
    [InlineData("https://user@github.com/user-attachments/assets/0b7c5f0e")]
    [InlineData("/user-attachments/assets/0b7c5f0e")]
    [InlineData("https://ghe.example.com/user-attachments/assets/0b7c5f0e")]
    public void WhenTheLinkIsNoUploadOnThisRepositorysProvider_ResolvesNothing(string link)
    {
        // Act
        IssueImageRequest? request = BuildSut("https://api.github.com").ResolveIssueImage(Slug, link);

        // Assert
        request.ShouldBeNull();
    }

    [Fact]
    public void WhenTheProviderIsAnEnterpriseServer_DoesNotTrustGitHubComPrivateImages()
    {
        // Arrange
        const string link = "https://private-user-images.githubusercontent.com/1/2-3.png?jwt=signed";

        // Act
        IssueImageRequest? request = BuildSut("https://ghe.example.com/api/v3/").ResolveIssueImage(Slug, link);

        // Assert
        request.ShouldBeNull();
    }
}
