using System.Net;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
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

public sealed class GetMergeCommitAsync
{
    private static readonly Uri ValidBaseUrl = new("https://api.github.com");

    // Captured 2026-12-02 from GET repos/cli/cli/pulls/15206, cut to four fields.
    private const string CapturedMerged = """
        {"number":15206,"state":"closed","merged_at":"2026-12-01T17:14:29Z","merge_commit_sha":"ca8061f07b5114e99b114023e6bf6e0b97a5ad06"}
        """;

    // Captured 2026-12-02 from GET repos/octocat/Hello-World/pulls/1, cut to four fields: a pull request closed
    // unmerged still carries the test merge commit GitHub built for it.
    private const string CapturedUnmerged = """
        {"number":1,"state":"closed","merged_at":null,"merge_commit_sha":"f13731c44acf96f2e5d6f0080f54e09215e36248"}
        """;

    private static IIssueProvider BuildSut(DelegatingHandler handler)
    {
        HttpClient httpClient = new(handler);
        GitHubHttpClient gitHubHttpClient = new(
            httpClient,
            NullLogger<GitHubHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);
        return new GitHubIssueProvider(
            gitHubHttpClient,
            new GitHubJobLogClient(httpClient),
            new ActionableFeedbackPolicy(TimeProvider.System),
            WriteAccessFilters.Create(),
            WriteAccessFilters.CreateTextAcceptance(),
            "token",
            ValidBaseUrl);
    }

    private static Task<Result<MergeCommitLookup>> ReadAsync(IIssueProvider sut, int number) =>
        sut.GetMergeCommitAsync(
            RepositorySlug.Create("cli/cli").ValueOrThrow(),
            $"https://github.com/cli/cli/pull/{number}",
            CancellationToken.None);

    [Fact]
    public async Task WhenThePullRequestMerged_ReturnsItsMergeCommit()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, CapturedMerged);
        IIssueProvider sut = BuildSut(handler);

        // Act
        Result<MergeCommitLookup> result = await ReadAsync(sut, 15206);

        // Assert
        result.ValueOrThrow().ShouldBe(new MergeCommitLookup.Landed(CommitSha.From("ca8061f07b5114e99b114023e6bf6e0b97a5ad06")));
        handler.LastRequest.ShouldNotBeNull().RequestUri.ShouldNotBeNull().AbsolutePath
            .ShouldBe("/repos/cli/cli/pulls/15206");
    }

    [Fact]
    public async Task WhenThePullRequestDidNotMerge_ReturnsNoCommit()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, CapturedUnmerged);
        IIssueProvider sut = BuildSut(handler);

        // Act
        Result<MergeCommitLookup> result = await ReadAsync(sut, 1);

        // Assert
        result.ValueOrThrow().ShouldBeOfType<MergeCommitLookup.NotLanded>();
    }

    [Fact]
    public async Task WhenTheProviderFails_Fails()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.BadGateway, "{}");
        IIssueProvider sut = BuildSut(handler);

        // Act
        Result<MergeCommitLookup> result = await ReadAsync(sut, 15206);

        // Assert
        result.ShouldBeOfType<Result<MergeCommitLookup>.Failure>();
    }
}
