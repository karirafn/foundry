using System.Net;
using System.Text;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using ProviderChecks = Foundry.Modules.Monitoring.Features.Providers.Checks.Checks;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Providers.GitHubChecksTests;

/// <summary>
/// A workflow run has no check runs until its jobs are created, so the rollup alone cannot show that it is unfinished.
/// Suite shapes are captured from GitHub's GraphQL API on 2026-12-29: the Netlify and skipped suites from
/// karirafn/foundry pull request 1957, the <c>PENDING</c> suite of a run held by its concurrency group from
/// grafana/grafana run 52529294641, the jobless <c>QUEUED</c> one from microsoft/vscode run 47900901541 and the one
/// awaiting an approval, beside a <c>SUCCESS</c> rollup, from microsoft/vscode run 52517452814.
/// </summary>
public sealed class GetChecksAsync_WorkflowRuns
{
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/42";

    private const string SuccessRollup =
        """{"state":"SUCCESS","contexts":{"nodes":[{"__typename":"CheckRun","name":"auto-merge","conclusion":"SKIPPED"}]}}""";

    private const string FailureRollup =
        """{"state":"FAILURE","contexts":{"nodes":[{"__typename":"CheckRun","name":"web","conclusion":"FAILURE"}]}}""";

    private const string AppSuiteWithoutChecks = """{"status":"QUEUED","conclusion":null,"workflowRun":null}""";

    private const string SkippedRun =
        """{"status":"COMPLETED","conclusion":"SKIPPED","workflowRun":{"databaseId":52528607399}}""";

    private const string SucceededRun =
        """{"status":"COMPLETED","conclusion":"SUCCESS","workflowRun":{"databaseId":52528607368}}""";

    private const string RunAwaitingApproval =
        """{"status":"COMPLETED","conclusion":"ACTION_REQUIRED","workflowRun":{"databaseId":52517452814}}""";

    private static readonly Uri BaseUrl = new("https://api.github.com");

    [Theory]
    [InlineData("QUEUED")]
    [InlineData("PENDING")]
    [InlineData("REQUESTED")]
    [InlineData("WAITING")]
    [InlineData("IN_PROGRESS")]
    public async Task WhenOnlyASkippedCheckIsVisibleAndAWorkflowRunIsUnfinished_ReturnsPending(string status)
    {
        // Arrange
        PagedHandler handler = new(Response(SuccessRollup, [AppSuiteWithoutChecks, UnfinishedRun(status), SkippedRun]));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Pending>();
    }

    [Fact]
    public async Task WhenAWorkflowRunAwaitsApproval_ReturnsPending()
    {
        // Arrange
        PagedHandler handler = new(Response(SuccessRollup, [RunAwaitingApproval, SkippedRun]));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Pending>();
    }

    [Fact]
    public async Task WhenOnlyAnotherAppsSuiteIsUnfinished_ReturnsGreen()
    {
        // Arrange
        PagedHandler handler = new(Response(SuccessRollup, [AppSuiteWithoutChecks, SucceededRun, SkippedRun]));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Green>();
    }

    [Fact]
    public async Task WhenNoCheckIsVisibleAndAWorkflowRunIsUnfinished_ReturnsPending()
    {
        // Arrange
        PagedHandler handler = new(Response("null", [AppSuiteWithoutChecks, UnfinishedRun("QUEUED")]));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Pending>();
    }

    [Fact]
    public async Task WhenNoCheckIsVisibleAndOnlyAnotherAppsSuiteIsUnfinished_ReturnsNoneDetected()
    {
        // Arrange
        PagedHandler handler = new(Response("null", [AppSuiteWithoutChecks]));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.NoneDetected>();
    }

    [Fact]
    public async Task WhenACheckFailedAndAWorkflowRunIsUnfinished_ReturnsRed()
    {
        // Arrange
        PagedHandler handler = new(Response(FailureRollup, [UnfinishedRun("QUEUED")]));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Red>()
            .FailingChecks.Select(check => check.Name).ShouldBe(["web"]);
    }

    [Fact]
    public async Task WhenTheUnfinishedWorkflowRunIsOnALaterPageOfSuites_ReturnsPending()
    {
        // Arrange
        PagedHandler handler = new(
            Response(SuccessRollup, [SkippedRun], nextCursor: "page-1-end"),
            Response(SuccessRollup, [UnfinishedRun("QUEUED")]));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Pending>();
        handler.RequestBodies.Count.ShouldBe(2);
        string secondBody = handler.RequestBodies[1];
        secondBody.ShouldContain("\"suitesAfter\":\"page-1-end\"");
    }

    [Fact]
    public async Task WhenEveryPageOfSuitesIsFinished_ReturnsGreen()
    {
        // Arrange
        PagedHandler handler = new(
            Response(SuccessRollup, [SkippedRun], nextCursor: "page-1-end"),
            Response(SuccessRollup, [SucceededRun]));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Green>();
    }

    [Fact]
    public async Task WhenThePagesOfSuitesNeverEnd_StopsReadingAndReturnsPending()
    {
        // Arrange
        PagedHandler handler = new(Response(SuccessRollup, [SkippedRun], nextCursor: "again"));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Pending>();
        handler.RequestBodies.Count.ShouldBe(GitHubHttpClient.MaxCheckSuitePages);
    }

    [Theory]
    [InlineData("SUCCESS", typeof(ProviderChecks.Green))]
    [InlineData("PENDING", typeof(ProviderChecks.Pending))]
    public async Task WhenTheTokenCannotReadTheCheckSuites_ReturnsTheRollupVerdict(string state, Type expected)
    {
        // Arrange
        string rollup = $$$"""{"state":"{{{state}}}","contexts":{"nodes":[]}}""";
        PagedHandler handler = new(ResponseWithError(
            rollup,
            suites: "null",
            errorPath: """["repository","pullRequest","commits","nodes",0,"commit","checkSuites"]"""));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType(expected);
    }

    [Fact]
    public async Task WhenTheTokenCannotReadTheWorkflowRunOfASuite_ReturnsTheRollupVerdict()
    {
        // Arrange
        PagedHandler handler = new(ResponseWithError(
            SuccessRollup,
            suites: """{"pageInfo":{"hasNextPage":false,"endCursor":null},"nodes":[{"status":"QUEUED","conclusion":null,"workflowRun":null}]}""",
            errorPath: """["repository","pullRequest","commits","nodes",0,"commit","checkSuites","nodes",0,"workflowRun"]"""));

        // Act
        ProviderChecks verdict = await ReadAsync(handler);

        // Assert
        verdict.ShouldBeOfType<ProviderChecks.Green>();
    }

    [Theory]
    [InlineData("statusCheckRollup", "FORBIDDEN")]
    [InlineData("checkSuites", "INTERNAL")]
    public async Task WhenTheRollupIsForbiddenOrTheSuitesFailForAnotherReason_ReturnsAFailure(string field, string type)
    {
        // Arrange
        PagedHandler handler = new(ResponseWithError(
            SuccessRollup,
            suites: "null",
            errorPath: $$"""["repository","pullRequest","commits","nodes",0,"commit","{{field}}"]""",
            errorType: type));

        // Act
        Result<ProviderChecks> result = await BuildSut(handler).GetChecksAsync(
            BaseUrl,
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            PullRequestUrl,
            token: "github_pat_token",
            CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    private static async Task<ProviderChecks> ReadAsync(PagedHandler handler)
    {
        Result<ProviderChecks> result = await BuildSut(handler).GetChecksAsync(
            BaseUrl,
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            PullRequestUrl,
            token: "github_pat_token",
            CancellationToken.None);

        return result.ShouldBeOfType<Result<ProviderChecks>.Success>().Value;
    }

    private static GitHubHttpClient BuildSut(HttpMessageHandler handler) =>
        new(
            new HttpClient(handler),
            NullLogger<GitHubHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);

    private static string UnfinishedRun(string status) =>
        $$$"""{"status":"{{{status}}}","conclusion":null,"workflowRun":{"databaseId":52528607368}}""";

    private static string Response(string rollup, IReadOnlyList<string> suites, string? nextCursor = null)
    {
        string pageInfo = nextCursor is null
            ? """{"hasNextPage":false,"endCursor":"end"}"""
            : $$"""{"hasNextPage":true,"endCursor":"{{nextCursor}}"}""";

        string connection = $$"""{"pageInfo":{{pageInfo}},"nodes":[{{string.Join(',', suites)}}]}""";

        return $$$"""{"data":{{{Data(rollup, connection)}}}}""";
    }

    // GitHub answers a field the token may not read with null data and an error naming its path; the rest is served.
    private static string ResponseWithError(
        string rollup,
        string suites,
        string errorPath,
        string errorType = "FORBIDDEN") =>
        $$"""
        {
          "data":{{Data(rollup, suites)}},
          "errors":[{"type":"{{errorType}}","path":{{errorPath}},"message":"Resource not accessible by personal access token"}]
        }
        """;

    private static string Data(string rollup, string suites) =>
        $$"""
        {"repository":{"pullRequest":{"commits":{"nodes":[
          {"commit":{"statusCheckRollup":{{rollup}},"checkSuites":{{suites}} } }
        ] } } } }
        """;

    /// <summary>Answers each request with the next response, and repeats the last one.</summary>
    private sealed class PagedHandler(params string[] responses) : HttpMessageHandler
    {
        private readonly List<string> _requestBodies = [];

        public IReadOnlyList<string> RequestBodies => _requestBodies;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string response = responses[Math.Min(_requestBodies.Count, responses.Length - 1)];
            _requestBodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json"),
            };
        }
    }
}
