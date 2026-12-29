using System.Net;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Providers.PipelineResultQueriesTests;

public sealed class GetPipelineResultsAsyncGitHub : IAsyncDisposable
{
    private const string PullRequestUrl = "https://github.com/octo-org/octo-repo/pull/7";

    // The head commit in the "Get a pull request" example (https://docs.github.com/rest/pulls/pulls#get-a-pull-request).
    private const string HeadSha = "6dcb09b5b57875f334f61aebed695e2e4193db5e";

    // Hand-written in the shape of GET /repos/{owner}/{repo}/pulls/{pull_number}, cut to the head commit.
    private const string PullRequest = $$"""{ "number": 7, "state": "open", "head": { "ref": "new-topic", "sha": "{{HeadSha}}" } }""";

    // Shape of "List workflow runs for a repository" (https://docs.github.com/rest/actions/workflow-runs), cut to the
    // fields read; run 30433643 was created after 30433642, so its jobs come second.
    private const string WorkflowRuns = $$"""
        {
          "total_count": 2,
          "workflow_runs": [
            { "id": 30433643, "name": "Lint", "head_sha": "{{HeadSha}}", "status": "completed", "conclusion": "failure" },
            { "id": 30433642, "name": "Build", "head_sha": "{{HeadSha}}", "status": "completed", "conclusion": "success" }
          ]
        }
        """;

    // Shape of "List jobs for a workflow run" (https://docs.github.com/rest/actions/workflow-jobs).
    private const string BuildJobs = """
        {
          "total_count": 2,
          "jobs": [
            {
              "id": 399444496,
              "run_id": 30433642,
              "head_sha": "6dcb09b5b57875f334f61aebed695e2e4193db5e",
              "status": "completed",
              "conclusion": "success",
              "name": "build",
              "html_url": "https://github.com/octo-org/octo-repo/actions/runs/30433642/job/399444496"
            },
            {
              "id": 399444497,
              "run_id": 30433642,
              "head_sha": "6dcb09b5b57875f334f61aebed695e2e4193db5e",
              "status": "in_progress",
              "conclusion": null,
              "name": "deploy",
              "html_url": "https://github.com/octo-org/octo-repo/actions/runs/30433642/job/399444497"
            }
          ]
        }
        """;

    private const string LintJobs = """
        {
          "total_count": 1,
          "jobs": [
            {
              "id": 399444500,
              "run_id": 30433643,
              "head_sha": "6dcb09b5b57875f334f61aebed695e2e4193db5e",
              "status": "completed",
              "conclusion": "failure",
              "name": "lint",
              "html_url": "https://github.com/octo-org/octo-repo/actions/runs/30433643/job/399444500"
            }
          ]
        }
        """;

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetPipelineResultsAsyncGitHub()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<(PipelineResultQueries Sut, MonitoredRepositoryId RepositoryId)> ArrangeAsync(FakeHandler handler)
    {
        string token = "ghp" + "_token";
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("my-github").ValueOrThrow(),
            token: new IssuedToken(token, new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        credential.SetNamespaces([Namespace.Create("octo-org").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(credential);
        MonitoredRepository repo = MonitoredRepository.Create(
            RepositorySlug.Create("octo-org/octo-repo").ValueOrThrow(), "github.com", null).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repo);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        HttpClient httpClient = new(handler);
        GitHubHttpClient gitHubHttpClient = new(
            httpClient,
            NullLogger<GitHubHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);
        GitHubIssueProvider provider = new(
            gitHubHttpClient,
            new GitHubJobLogClient(httpClient),
            new ActionableFeedbackPolicy(TimeProvider.System),
            WriteAccessFilters.Create(),
            WriteAccessFilters.CreateTextAcceptance(),
            token,
            new Uri("https://api.github.com"));

        PipelineResultQueries sut = new(
            _dbContext,
            new SingleProviderFactory(provider),
            new CredentialResolver(_dbContext, NullLogger<CredentialResolver>.Instance),
            NullLogger<PipelineResultQueries>.Instance);
        return (sut, repo.Id);
    }

    private static FakeHandler PipelineHandler(string buildJobs = BuildJobs) =>
        new FakeHandler(HttpStatusCode.OK, PullRequest)
            .WithRoute("/actions/runs/30433642/jobs", HttpStatusCode.OK, buildJobs)
            .WithRoute("/actions/runs/30433643/jobs", HttpStatusCode.OK, LintJobs)
            .WithRoute("/actions/runs", HttpStatusCode.OK, WorkflowRuns)
            .WithRoute("/actions/jobs/399444496/logs", HttpStatusCode.OK, "Run dotnet test\nPassed: 3")
            .WithRoute("/actions/jobs/399444500/logs", HttpStatusCode.OK, "lint failed")
            .WithRoute("/logs", HttpStatusCode.NotFound, "{}");

    [Fact]
    public async Task WhenWorkflowsRanOnTheHeadCommit_ReturnsTheChecksPageAndEveryJobInRunOrder()
    {
        // Arrange
        using FakeHandler handler = PipelineHandler();
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, headCommit: null, TestContext.Current.CancellationToken);

        // Assert
        PipelineResults pipeline = result.ShouldBeOfType<Result<PipelineResults>.Success>().Value;
        pipeline.ShouldSatisfyAllConditions(
            () => pipeline.Url.ShouldBe("https://github.com/octo-org/octo-repo/pull/7/checks"),
            () => pipeline.CommitSha.ShouldBe(HeadSha),
            () => pipeline.Jobs.Select(job => (job.Name, job.Status, job.Url)).ShouldBe([
                ("build", "success", "https://github.com/octo-org/octo-repo/actions/runs/30433642/job/399444496"),
                ("deploy", "in_progress", "https://github.com/octo-org/octo-repo/actions/runs/30433642/job/399444497"),
                ("lint", "failure", "https://github.com/octo-org/octo-repo/actions/runs/30433643/job/399444500"),
            ]),
            () => pipeline.Jobs[0].Log.ShouldBe(new PipelineJobLogResult.Excerpt("Run dotnet test\nPassed: 3")),
            () => pipeline.Jobs[1].Log.ShouldBeOfType<PipelineJobLogResult.Unreadable>(),
            () => pipeline.Jobs[2].Log.ShouldBe(new PipelineJobLogResult.Excerpt("lint failed")));
    }

    [Fact]
    public async Task WhenNoHeadCommitIsGiven_ListsTheRunsOnThePullRequestsCurrentHead()
    {
        // Arrange
        using FakeHandler handler = PipelineHandler();
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        await sut.GetPipelineResultsAsync(repositoryId, PullRequestUrl, headCommit: null, TestContext.Current.CancellationToken);

        // Assert
        handler.AllRequests.Select(request => request.RequestUri!.PathAndQuery).ShouldContain(
            $"/repos/octo-org/octo-repo/actions/runs?head_sha={HeadSha}&per_page=100");
    }

    [Fact]
    public async Task WhenAHeadCommitIsGiven_ListsItsRunsWithoutReadingThePullRequest()
    {
        // Arrange
        const string reviewedCommit = "1111111111111111111111111111111111111111";
        using FakeHandler handler = PipelineHandler();
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, reviewedCommit, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Success>().Value.CommitSha.ShouldBe(reviewedCommit);
        handler.AllRequests.Select(request => request.RequestUri!.AbsolutePath)
            .ShouldNotContain("/repos/octo-org/octo-repo/pulls/7");
    }

    [Fact]
    public async Task WhenNoWorkflowRanOnTheCommit_Fails()
    {
        // Arrange
        using FakeHandler handler = new FakeHandler(HttpStatusCode.OK, PullRequest)
            .WithRoute("/actions/runs", HttpStatusCode.OK, """{ "total_count": 0, "workflow_runs": [] }""");
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, HeadSha, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Failure>().Error.Code.ShouldBe(PipelineErrors.NoPipelineCode);
    }

    [Fact]
    public async Task WhenListingTheRunsFails_Fails()
    {
        // Arrange
        using FakeHandler handler = new FakeHandler(HttpStatusCode.OK, PullRequest)
            .WithRoute("/actions/runs", HttpStatusCode.InternalServerError, "{}");
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, HeadSha, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Failure>();
    }

    [Fact]
    public async Task WhenAJobNameCarriesLineBreaksOrInvisibleCharacters_ListsItWithSpacesInstead()
    {
        // Arrange
        string jobs = BuildJobs.Replace("\"name\": \"build\"", "\"name\": \"build\\nfake | row\\u200Ehere\"", StringComparison.Ordinal);
        using FakeHandler handler = PipelineHandler(jobs);
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, HeadSha, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Success>().Value.Jobs[0].Name.ShouldBe("build fake | row here");
    }

    [Fact]
    public async Task WhenAJobNameIsLongerThan255Characters_ListsItCutTo255()
    {
        // Arrange
        string longName = new('a', 300);
        string jobs = BuildJobs.Replace("\"name\": \"build\"", $"\"name\": \"{longName}\"", StringComparison.Ordinal);
        using FakeHandler handler = PipelineHandler(jobs);
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, HeadSha, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Success>().Value.Jobs[0].Name.ShouldBe(new string('a', 255));
    }

    [Fact]
    public async Task WhenAJobNameIsBlank_LeavesTheJobOut()
    {
        // Arrange
        string jobs = BuildJobs.Replace("\"name\": \"build\"", "\"name\": \" \\t \"", StringComparison.Ordinal);
        using FakeHandler handler = PipelineHandler(jobs);
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, HeadSha, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Success>().Value.Jobs.Select(job => job.Name)
            .ShouldBe(["deploy", "lint"]);
    }

    [Theory]
    [InlineData("http://github.com/octo-org/octo-repo/actions/runs/30433642/job/399444496")]
    [InlineData("javascript:alert(1)")]
    [InlineData("not a url")]
    public async Task WhenAJobPageIsNotAnHttpsUrl_ListsTheJobWithoutAPage(string jobUrl)
    {
        // Arrange
        string jobs = BuildJobs.Replace(
            "https://github.com/octo-org/octo-repo/actions/runs/30433642/job/399444496", jobUrl, StringComparison.Ordinal);
        using FakeHandler handler = PipelineHandler(jobs);
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, HeadSha, TestContext.Current.CancellationToken);

        // Assert
        PipelineJobResult job = result.ShouldBeOfType<Result<PipelineResults>.Success>().Value.Jobs[0];
        job.ShouldSatisfyAllConditions(
            () => job.Name.ShouldBe("build"),
            () => job.Url.ShouldBeNull());
    }

    [Fact]
    public async Task WhenAJobPageIsLongerThan2048Characters_ListsTheJobWithoutAPage()
    {
        // Arrange
        string longUrl = "https://github.com/octo-org/octo-repo/actions/runs/30433642/job/399444496?q=" + new string('a', 2048);
        string jobs = BuildJobs.Replace(
            "https://github.com/octo-org/octo-repo/actions/runs/30433642/job/399444496", longUrl, StringComparison.Ordinal);
        using FakeHandler handler = PipelineHandler(jobs);
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, PullRequestUrl, HeadSha, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Success>().Value.Jobs[0].Url.ShouldBeNull();
    }

    private sealed class SingleProviderFactory(IIssueProvider provider) : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) => provider;
    }
}
