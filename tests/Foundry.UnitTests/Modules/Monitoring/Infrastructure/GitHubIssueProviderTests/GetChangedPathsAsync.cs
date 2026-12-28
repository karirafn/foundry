using System.Net;
using System.Text;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.Merge;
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

/// <summary>
/// The changed-paths read the merge step checks for CI files. Field names follow GitHub's REST docs: "Get a pull
/// request" (<c>head.sha</c>, <c>changed_files</c>) and "List pull requests files" (<c>filename</c>,
/// <c>previous_filename</c>, <c>status</c> <c>renamed</c>), https://docs.github.com/en/rest/pulls/pulls.
/// </summary>
public sealed class GetChangedPathsAsync
{
    private static readonly Uri ValidBaseUrl = new("https://api.github.com");
    private const string Head = "6dcb09b5b57875f334f61aebed695e2e4193db5e";
    private const string PullPath = "/repos/owner/repo/pulls/42";
    private const string FilesPath = "/repos/owner/repo/pulls/42/files";

    private static string PullJson(string changedFiles, string head = Head) =>
        $$"""{"number":42,"state":"open","head":{"ref":"feat/42-x","sha":"{{head}}"},"changed_files":{{changedFiles}}}""";

    private static string FilesJson(params string[] files) => "[" + string.Join(",", files) + "]";

    private static string File(string filename) =>
        $$"""{"sha":"bbcd538c8e72b8c175046e27cc8f907076331401","filename":"{{filename}}","status":"modified","additions":1,"deletions":0,"changes":1}""";

    private static string Renamed(string filename, string previous) =>
        $$"""{"sha":"bbcd538c8e72b8c175046e27cc8f907076331401","filename":"{{filename}}","status":"renamed","previous_filename":"{{previous}}"}""";

    private static IIssueProvider BuildSut(RoutingHandler handler)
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

    private static Task<Result<ChangedPaths>> ReadAsync(RoutingHandler handler) =>
        BuildSut(handler).GetChangedPathsAsync(
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            "https://github.com/owner/repo/pull/42",
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task WhenEveryFileIsListed_ReturnsTheHeadAndThePathsAsComplete()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(PullPath, HttpStatusCode.OK, PullJson("2"));
        handler.On(FilesPath + "?per_page=100&page=1", HttpStatusCode.OK, FilesJson(File("src/a.cs"), File(".github/workflows/ci.yml")));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.ShouldBe(changed with { HeadSha = Head, IsComplete = true });
        changed.Paths.ShouldBe(["src/a.cs", ".github/workflows/ci.yml"]);
    }

    [Fact]
    public async Task WhenAFileIsRenamed_ReturnsBothItsNewAndItsOldPath()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(PullPath, HttpStatusCode.OK, PullJson("1"));
        handler.On(FilesPath + "?per_page=100&page=1", HttpStatusCode.OK, FilesJson(Renamed("ci/old.yml", ".github/workflows/old.yml")));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.Paths.ShouldBe(["ci/old.yml", ".github/workflows/old.yml"]);
        changed.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheFilesSpanTwoPages_ReadsBoth()
    {
        // Arrange
        string[] firstPage = Enumerable.Range(0, 100).Select(i => File($"src/f{i}.cs")).ToArray();
        RoutingHandler handler = new();
        handler.On(PullPath, HttpStatusCode.OK, PullJson("101"));
        handler.On(FilesPath + "?per_page=100&page=1", HttpStatusCode.OK, FilesJson(firstPage));
        handler.On(FilesPath + "?per_page=100&page=2", HttpStatusCode.OK, FilesJson(File(".foundry/checks.sh")));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.Paths.Count.ShouldBe(101);
        changed.Paths[^1].ShouldBe(".foundry/checks.sh");
        changed.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenFewerFilesAreListedThanCounted_IsIncomplete()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(PullPath, HttpStatusCode.OK, PullJson("3"));
        handler.On(FilesPath + "?per_page=100&page=1", HttpStatusCode.OK, FilesJson(File("src/a.cs")));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.IsComplete.ShouldBeFalse();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"3\"")]
    public async Task WhenTheCountIsNotAPlainNumber_IsIncompleteWithoutListingFiles(string changedFiles)
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(PullPath, HttpStatusCode.OK, PullJson(changedFiles));

        // Act
        ChangedPaths changed = (await ReadAsync(handler)).ValueOrThrow();

        // Assert
        changed.IsComplete.ShouldBeFalse();
        handler.RequestedPaths.ShouldBe([PullPath]);
    }

    [Fact]
    public async Task WhenThePullRequestReadFails_Fails()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(PullPath, HttpStatusCode.BadGateway, "{}");

        // Act
        Result<ChangedPaths> result = await ReadAsync(handler);

        // Assert
        result.ShouldBeOfType<Result<ChangedPaths>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }

    [Fact]
    public async Task WhenTheFilesReadFails_Fails()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(PullPath, HttpStatusCode.OK, PullJson("1"));
        handler.On(FilesPath + "?per_page=100&page=1", HttpStatusCode.ServiceUnavailable, "{}");

        // Act
        Result<ChangedPaths> result = await ReadAsync(handler);

        // Assert
        result.ShouldBeOfType<Result<ChangedPaths>.Failure>();
    }

    [Fact]
    public async Task WhenThePullRequestHasNoHead_Fails()
    {
        // Arrange
        RoutingHandler handler = new();
        handler.On(PullPath, HttpStatusCode.OK, """{"number":42,"changed_files":1}""");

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
