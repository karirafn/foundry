using System.Net;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabIssueProviderTests;

public sealed class DeleteBranchAsync
{
    private static readonly Uri ValidBaseUrl = new("https://gitlab.com/api/v4");

    private static RepositorySlug ValidSlug =>
        RepositorySlug.Create("group/project").ValueOrThrow();

    private static GitLabIssueProvider BuildSut(SequentialFakeHandler handler)
    {
        return IssueProviders.CreateGitLab(handler, baseUrl: ValidBaseUrl);
    }

    [Fact]
    public async Task WhenBranchIsAWorkBranch_DeletesIt()
    {
        // Arrange
        SequentialFakeHandler handler = new(
        [
            (HttpStatusCode.OK, """{ "id": 1, "default_branch": "main" }"""),
            (HttpStatusCode.NoContent, string.Empty),
        ]);
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await sut.DeleteBranchAsync(ValidSlug, "feat/42-add-retry", CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<bool>.Success>().Value.ShouldBeTrue();
        handler.Requests[^1].Method.ShouldBe(HttpMethod.Delete);
    }

    [Fact]
    public async Task WhenBranchIsTheDefaultBranch_RefusesWithoutDeleting()
    {
        // Arrange
        SequentialFakeHandler handler = new([(HttpStatusCode.OK, """{ "id": 1, "default_branch": "main" }""")]);
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await sut.DeleteBranchAsync(ValidSlug, "main", CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<bool>.Failure>().Error.Code.ShouldBe(BranchDeletionErrors.DefaultBranchCode);
        handler.Requests.ShouldNotContain(r => r.Method == HttpMethod.Delete);
    }
}
