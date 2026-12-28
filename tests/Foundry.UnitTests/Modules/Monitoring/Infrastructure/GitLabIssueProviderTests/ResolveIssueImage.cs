using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.IssueImages;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Shared;
using Foundry.Testing;

using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabIssueProviderTests;

public sealed class ResolveIssueImage
{
    private const string Token = "account-token";
    private const string Secret = "0123456789abcdef0123456789abcdef";
    private static readonly Uri ApiBaseUrl = new("https://gitlab.example.com/api/v4");

    private static RepositorySlug Slug => RepositorySlug.Create("group/project").ValueOrThrow();

    private static GitLabIssueProvider BuildSut()
    {
        GitLabHttpClient gitLabHttpClient = new(new HttpClient(new FakeHandler(System.Net.HttpStatusCode.OK, "{}")), NullLogger<GitLabHttpClient>.Instance, new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))), new InMemoryProviderRateBudget(), TimeProvider.System);
        return new GitLabIssueProvider(gitLabHttpClient, new ActionableFeedbackPolicy(TimeProvider.System), WriteAccessFilters.Create(), WriteAccessFilters.CreateTextAcceptance(), Token, ApiBaseUrl);
    }

    [Theory]
    [InlineData($"/uploads/{Secret}/screen shot.png")]
    [InlineData($"https://gitlab.example.com/group/project/uploads/{Secret}/screen shot.png")]
    public void WhenTheLinkIsAnUploadOfTheProject_FetchesItThroughTheUploadsApiWithTheToken(string link)
    {
        // Act
        IssueImageRequest? request = BuildSut().ResolveIssueImage(Slug, link);

        // Assert
        request.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => request.Url.AbsoluteUri.ShouldBe(
                $"https://gitlab.example.com/api/v4/projects/group%2Fproject/uploads/{Secret}/screen%20shot.png"),
            () => request.Credential.ShouldBe(new IssueImageCredential("PRIVATE-TOKEN", Token)));
    }

    [Theory]
    [InlineData("https://example.com/shot.png")]
    [InlineData($"https://gitlab.example.com/other/project/uploads/{Secret}/shot.png")]
    [InlineData($"https://elsewhere.example.com/group/project/uploads/{Secret}/shot.png")]
    [InlineData("/uploads/not-a-secret/shot.png")]
    [InlineData($"/uploads/{Secret}/nested/shot.png")]
    public void WhenTheLinkIsNoUploadOfTheProject_ResolvesNothing(string link)
    {
        // Act
        IssueImageRequest? request = BuildSut().ResolveIssueImage(Slug, link);

        // Assert
        request.ShouldBeNull();
    }
}
