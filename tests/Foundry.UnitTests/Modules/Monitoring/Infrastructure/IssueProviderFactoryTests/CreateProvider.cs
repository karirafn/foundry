using System.Net;

using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.IssueProviderFactoryTests;

public sealed class CreateProvider
{
    private static IIssueProviderFactory BuildSut()
    {
        FakeHandler handler = new(HttpStatusCode.OK, "[]");
        HttpClient httpClient = new(handler);
        DefaultBranchCache cache = new(new MemoryCache(Options.Create(new MemoryCacheOptions())));
        GitHubHttpClient gitHubHttpClient = new(httpClient, NullLogger<GitHubHttpClient>.Instance, cache, new InMemoryProviderRateBudget(), TimeProvider.System);
        GitLabHttpClient gitLabHttpClient = new(httpClient, NullLogger<GitLabHttpClient>.Instance, cache, new InMemoryProviderRateBudget(), TimeProvider.System);
        return new IssueProviderFactory(
            gitHubHttpClient, new GitHubJobLogClient(httpClient), gitLabHttpClient, new ActionableFeedbackPolicy(TimeProvider.System), WriteAccessFilters.Create(), WriteAccessFilters.CreateTextAcceptance());
    }

    [Fact]
    public void WhenAccountIsGitHubCredential_ReturnsIssueProvider()
    {
        // Arrange
        IIssueProviderFactory sut = BuildSut();
        GitHubCredential credential = GitHubCredential.Create(AccountName.Create("my-account").ValueOrThrow(), new IssuedToken("GITHUB_TOKEN", new TokenExpiry.NotChecked()), BaseUrl.Create("https://github.com").ValueOrThrow());

        // Act
        IIssueProvider provider = sut.CreateProvider(credential, "ghp_token123");

        // Assert
        provider.ShouldNotBeNull();
    }

    [Fact]
    public void WhenAccountIsGitLabCredential_ReturnsIssueProvider()
    {
        // Arrange
        IIssueProviderFactory sut = BuildSut();
        GitLabCredential credential = GitLabCredential.Create(AccountName.Create("my-gitlab").ValueOrThrow(), new IssuedToken("glpat_token", new TokenExpiry.NotChecked()), BaseUrl.Create("https://gitlab.com").ValueOrThrow());

        // Act
        IIssueProvider provider = sut.CreateProvider(credential, "glpat_token123");

        // Assert
        provider.ShouldNotBeNull();
    }

    [Fact]
    public void WhenCredentialTypeIsUnknown_ThrowsNotSupportedException()
    {
        // Arrange
        IIssueProviderFactory sut = BuildSut();
        UnknownAccount account = new();

        // Act
        Action act = () => sut.CreateProvider(account, "token");

        // Assert
        Should.Throw<NotSupportedException>(act);
    }
}
