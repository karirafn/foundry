using System.Net;
using System.Text;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.Merge;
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

/// <summary>
/// The changed-paths read the merge step checks for CI files. Field names and the <c>"1000+"</c> cap of
/// <c>changes_count</c> follow GitLab's "Merge requests API" docs (single merge request: <c>sha</c>,
/// <c>diff_refs.head_sha</c>, <c>changes_count</c>; list merge request diffs: <c>old_path</c>, <c>new_path</c>),
/// https://docs.gitlab.com/api/merge_requests/.
/// </summary>
public sealed class GetChangedPathsAsync
{
    private static readonly Uri ValidBaseUrl = new("https://gitlab.com/api/v4");
    private const string Head = "af5b13261899fb2c0db30abdd0af8b07cb44fdc5";
    private const string MergeRequestPath = "/api/v4/projects/group%2Fproject/merge_requests/7";
    private const string DiffsPath = "/api/v4/projects/group%2Fproject/merge_requests/7/diffs";

    private static string MergeRequestJson(string changesCount, string sha = Head, string diffHead = Head) =>
        $$"""
        {"iid":7,"state":"opened","sha":"{{sha}}","changes_count":{{changesCount}},
         "diff_refs":{"base_sha":"c380d3acebd181f13629a25d2e2acca46ffe1e00","head_sha":"{{diffHead}}","start_sha":"c380d3acebd181f13629a25d2e2acca46ffe1e00"} }
        """;

    private static string DiffsJson(params string[] diffs) => "[" + string.Join(",", diffs) + "]";

    private static string Diff(string oldPath, string newPath, bool renamed = false) =>
        $$"""{"old_path":"{{oldPath}}","new_path":"{{newPath}}","a_mode":"100644","b_mode":"100644","new_file":false,"renamed_file":{{(renamed ? "true" : "false")}},"deleted_file":false,"diff":"@@ -1 +1 @@"}""";

    private static IIssueProvider BuildSut(RoutingHandler handler)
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

    private static Task<Result<ChangedPaths>> ReadAsync(RoutingHandler handler) =>
        BuildSut(handler).GetChangedPathsAsync(
            RepositorySlug.Create("group/project").ValueOrThrow(),
            "https://gitlab.com/group/project/-/merge_requests/7",
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task WhenEveryFileIsListed_ReturnsTheHeadAndThePathsAsComplete()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(MergeRequestPath, HttpStatusCode.OK, MergeRequestJson("\"2\""));
        handler.On(DiffsPath + "?per_page=100&page=1", HttpStatusCode.OK, DiffsJson(Diff("src/a.cs", "src/a.cs"), Diff(".gitlab-ci.yml", ".gitlab-ci.yml")));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.HeadSha.ShouldBe(Head);
        changed.Paths.ShouldBe(["src/a.cs", ".gitlab-ci.yml"]);
        changed.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenAFileIsRenamed_ReturnsBothItsNewAndItsOldPath()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(MergeRequestPath, HttpStatusCode.OK, MergeRequestJson("\"1\""));
        handler.On(DiffsPath + "?per_page=100&page=1", HttpStatusCode.OK, DiffsJson(Diff(".gitlab/ci/build.yml", "ci/build.yml", renamed: true)));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.Paths.ShouldBe(["ci/build.yml", ".gitlab/ci/build.yml"]);
    }

    [Fact]
    public async Task WhenTheDiffsSpanTwoPages_ReadsBoth()
    {
        // Arrange
        string[] firstPage = Enumerable.Range(0, 100).Select(i => Diff($"src/f{i}.cs", $"src/f{i}.cs")).ToArray();
        RoutingHandler handler = new();
        handler.On(MergeRequestPath, HttpStatusCode.OK, MergeRequestJson("\"101\""));
        handler.On(DiffsPath + "?per_page=100&page=1", HttpStatusCode.OK, DiffsJson(firstPage));
        handler.On(DiffsPath + "?per_page=100&page=2", HttpStatusCode.OK, DiffsJson(Diff("action.yml", "action.yml")));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.Paths.Count.ShouldBe(101);
        changed.Paths[^1].ShouldBe("action.yml");
        changed.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenFewerDiffsAreListedThanCounted_IsIncomplete()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(MergeRequestPath, HttpStatusCode.OK, MergeRequestJson("\"5\""));
        handler.On(DiffsPath + "?per_page=100&page=1", HttpStatusCode.OK, DiffsJson(Diff("src/a.cs", "src/a.cs")));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.IsComplete.ShouldBeFalse();
    }

    [Theory]
    [InlineData("\"1000+\"")]
    [InlineData("null")]
    [InlineData("\"\"")]
    public async Task WhenTheCountIsNotAPlainNumber_IsIncompleteWithoutListingDiffs(string changesCount)
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(MergeRequestPath, HttpStatusCode.OK, MergeRequestJson(changesCount));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.IsComplete.ShouldBeFalse();
        handler.RequestedPaths.ShouldBe([MergeRequestPath]);
    }

    [Fact]
    public async Task WhenTheDiffIsNotGeneratedForTheHeadYet_FailsTransiently()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(MergeRequestPath, HttpStatusCode.OK, MergeRequestJson("\"1\"", diffHead: new string('2', 40)));

        // Act
        Result<ChangedPaths> result = await ReadAsync(handler);

        // Assert
        result.ShouldBeOfType<Result<ChangedPaths>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
        handler.RequestedPaths.ShouldBe([MergeRequestPath]);
    }

    [Fact]
    public async Task WhenTheMergeRequestReadFails_Fails()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(MergeRequestPath, HttpStatusCode.BadGateway, "{}");

        // Act
        Result<ChangedPaths> result = await ReadAsync(handler);

        // Assert
        result.ShouldBeOfType<Result<ChangedPaths>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }

    [Fact]
    public async Task WhenTheDiffsReadFails_Fails()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(MergeRequestPath, HttpStatusCode.OK, MergeRequestJson("\"1\""));
        handler.On(DiffsPath + "?per_page=100&page=1", HttpStatusCode.ServiceUnavailable, "{}");

        // Act
        Result<ChangedPaths> result = await ReadAsync(handler);

        // Assert
        result.ShouldBeOfType<Result<ChangedPaths>.Failure>();
    }

    private sealed class RoutingHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _routes = [];

        public List<string> RequestedPaths { get; } = [];

        public void On(string pathAndQuery, HttpStatusCode status, string body) => _routes[pathAndQuery] = (status, body);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string pathAndQuery = request.RequestUri!.PathAndQuery;
            RequestedPaths.Add(pathAndQuery);
            (HttpStatusCode status, string body) = _routes.TryGetValue(pathAndQuery, out (HttpStatusCode, string) route)
                ? route
                : (HttpStatusCode.NotFound, "{}");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
