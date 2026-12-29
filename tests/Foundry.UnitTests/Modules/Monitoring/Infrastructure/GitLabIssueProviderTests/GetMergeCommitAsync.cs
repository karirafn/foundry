using System.Net;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabIssueProviderTests;

public sealed class GetMergeCommitAsync
{
    private static readonly Uri ValidBaseUrl = new("https://gitlab.com/api/v4");

    // Captured 2026-12-02 from GET projects/gitlab-org%2Fgitlab-runner/merge_requests/8064 on gitlab.com, cut to five fields.
    private const string CapturedMergeCommit = """
        {"iid":8064,"state":"merged","sha":"94be72b5e601950030b3df482431c08d78c7f673","merge_commit_sha":"83fd4339c00a39d702dcb283c11caee60a87416e","squash_commit_sha":null}
        """;

    // Captured 2026-12-02 from GET projects/gitlab-org%2Fgitlab-runner/merge_requests/8058 on gitlab.com, cut to five
    // fields, with merge_commit_sha set to null as a fast-forward squash merge leaves it.
    private const string CapturedSquashOnly = """
        {"iid":8058,"state":"merged","sha":"7e274b4e5234f788e81147b2603952dfff79ffc1","merge_commit_sha":null,"squash_commit_sha":"2e887a02944e208039b5ea9ae234524034561d56"}
        """;

    // The same merge request with both commits null, as a fast-forward merge without squashing leaves them.
    private const string CapturedFastForward = """
        {"iid":8058,"state":"merged","sha":"7e274b4e5234f788e81147b2603952dfff79ffc1","merge_commit_sha":null,"squash_commit_sha":null}
        """;

    private const string Open = """
        {"iid":8058,"state":"opened","sha":"7e274b4e5234f788e81147b2603952dfff79ffc1","merge_commit_sha":null,"squash_commit_sha":null}
        """;

    private static IIssueProvider BuildSut(DelegatingHandler handler)
    {
        GitLabHttpClient gitLabHttpClient = new(
            new HttpClient(handler),
            NullLogger<GitLabHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);
        return new GitLabIssueProvider(
            gitLabHttpClient, new ActionableFeedbackPolicy(TimeProvider.System), WriteAccessFilters.Create(), WriteAccessFilters.CreateTextAcceptance(), "token", ValidBaseUrl);
    }

    private static Task<Result<MergeCommitLookup>> ReadAsync(IIssueProvider sut, int iid) =>
        sut.GetMergeCommitAsync(
            RepositorySlug.Create("gitlab-org/gitlab-runner").ValueOrThrow(),
            $"https://gitlab.com/gitlab-org/gitlab-runner/-/merge_requests/{iid}",
            CancellationToken.None);

    [Theory]
    [InlineData(CapturedMergeCommit, "83fd4339c00a39d702dcb283c11caee60a87416e")]
    [InlineData(CapturedSquashOnly, "2e887a02944e208039b5ea9ae234524034561d56")]
    [InlineData(CapturedFastForward, "7e274b4e5234f788e81147b2603952dfff79ffc1")]
    public async Task WhenTheMergeRequestMerged_ReturnsTheMergeThenSquashThenHeadCommit(string body, string expected)
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, body);
        IIssueProvider sut = BuildSut(handler);

        // Act
        Result<MergeCommitLookup> result = await ReadAsync(sut, 8064);

        // Assert
        result.ValueOrThrow().ShouldBe(new MergeCommitLookup.Landed(CommitSha.From(expected)));
        handler.LastRequest.ShouldNotBeNull().RequestUri.ShouldNotBeNull().AbsolutePath
            .ShouldBe("/api/v4/projects/gitlab-org%2Fgitlab-runner/merge_requests/8064");
    }

    [Fact]
    public async Task WhenTheMergeRequestIsNotMerged_ReturnsNoCommit()
    {
        // Arrange
        FakeHandler handler = new(HttpStatusCode.OK, Open);
        IIssueProvider sut = BuildSut(handler);

        // Act
        Result<MergeCommitLookup> result = await ReadAsync(sut, 8058);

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
        Result<MergeCommitLookup> result = await ReadAsync(sut, 8064);

        // Assert
        result.ShouldBeOfType<Result<MergeCommitLookup>.Failure>();
    }
}
