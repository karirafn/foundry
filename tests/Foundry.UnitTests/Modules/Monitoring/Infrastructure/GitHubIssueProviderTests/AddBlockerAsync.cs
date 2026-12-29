using System.Net;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitHubIssueProviderTests;

public sealed class AddBlockerAsync
{
    private static readonly Uri ValidBaseUrl = new("https://api.github.com");
    private const string ValidToken = "ghp_token";

    private static GitHubIssueProvider BuildSut(DelegatingHandler handler)
    {
        return IssueProviders.CreateGitHub(handler, token: ValidToken, baseUrl: ValidBaseUrl);
    }

    [Fact]
    public async Task WhenGitHubAcceptsTheLink_Succeeds()
    {
        // Arrange
        SequentialFakeHandler handler = new(
        [
            (HttpStatusCode.OK, """{ "id": 1, "number": 15 }"""),
            (HttpStatusCode.Created, """{ "id": 1, "number": 15 }"""),
        ]);
        IIssueProvider sut = BuildSut(handler);
        RepositorySlug slug = RepositorySlug.Create("owner/repo").ValueOrThrow();

        // Act
        Result result = await sut.AddBlockerAsync(slug, 42, 15, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }
}
