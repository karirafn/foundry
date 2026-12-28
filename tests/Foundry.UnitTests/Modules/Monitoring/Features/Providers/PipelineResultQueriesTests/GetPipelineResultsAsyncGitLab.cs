using System.Globalization;
using System.Net;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.GitLabChecksTests;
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

public sealed class GetPipelineResultsAsyncGitLab : IAsyncDisposable
{
    private const string MergeRequestUrl = "https://gitlab.com/foo/bar/-/merge_requests/7";
    private const string PipelineUrl = "https://example.com/foo/bar/-/pipelines/6";

    // The commit the documented jobs example (GitLabJobsByPipelineExample) ran on.
    private const string PipelineSha = "0ff3ae198f8601a285adcf5c0fff204ee6fba5fd";

    // Hand-written in the shape of GET projects/:id/merge_requests/:iid (https://docs.gitlab.com/api/merge_requests/),
    // cut to the head pipeline's id, sha and web_url.
    private static readonly string MergeRequest =
        $$"""{ "iid": 7, "state": "opened", "head_pipeline": { "id": {{GitLabJobsByPipelineExample.PipelineId}}, "sha": "{{PipelineSha}}", "status": "success", "web_url": "{{PipelineUrl}}" } }""";

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetPipelineResultsAsyncGitLab()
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
        GitLabCredential credential = GitLabCredential.Create(
            AccountName.Create("my-gitlab").ValueOrThrow(),
            new IssuedToken("glpat_token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        credential.SetNamespaces([Namespace.Create("foo").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(credential);
        MonitoredRepository repo = MonitoredRepository.Create(RepositorySlug.Create("foo/bar").ValueOrThrow(), "gitlab.com", null).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repo);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        GitLabHttpClient httpClient = new(
            new HttpClient(handler),
            NullLogger<GitLabHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);
        GitLabIssueProvider provider = new(
            httpClient,
            new ActionableFeedbackPolicy(TimeProvider.System),
            WriteAccessFilters.Create(),
            WriteAccessFilters.CreateTextAcceptance(),
            "glpat_token",
            new Uri("https://gitlab.com/api/v4"));

        PipelineResultQueries sut = new(
            _dbContext,
            new SingleProviderFactory(provider),
            new CredentialResolver(_dbContext, NullLogger<CredentialResolver>.Instance),
            NullLogger<PipelineResultQueries>.Instance);
        return (sut, repo.Id);
    }

    [Fact]
    public async Task WhenTheHeadPipelineRanOnTheCommit_ReturnsItsPageAndEveryJobsStatusPageAndLog()
    {
        // Arrange
        using FakeHandler handler = new FakeHandler(HttpStatusCode.OK, MergeRequest)
            .WithRoute($"/pipelines/{GitLabJobsByPipelineExample.PipelineId}/jobs", HttpStatusCode.OK, GitLabJobsByPipelineExample.Response)
            .WithRoute("/jobs/6/trace", HttpStatusCode.OK, "rspec\nPassed: 3")
            .WithRoute("/jobs/7/trace", HttpStatusCode.NotFound, "{}");
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, MergeRequestUrl, PipelineSha, TestContext.Current.CancellationToken);

        // Assert
        PipelineResults pipeline = result.ShouldBeOfType<Result<PipelineResults>.Success>().Value;
        pipeline.ShouldSatisfyAllConditions(
            () => pipeline.Url.ShouldBe(PipelineUrl),
            () => pipeline.CommitSha.ShouldBe(PipelineSha),
            () => pipeline.Jobs.Select(job => (job.Name, job.Status, job.Url)).ShouldBe([
                ("rspec:other", "failed", "https://example.com/foo/bar/-/jobs/6"),
                ("teaspoon", "failed", "https://example.com/foo/bar/-/jobs/7"),
            ]),
            () => pipeline.Jobs[0].Log.ShouldBe(new PipelineJobLogResult.Excerpt("rspec\nPassed: 3")),
            () => pipeline.Jobs[1].Log.ShouldBeOfType<PipelineJobLogResult.Unreadable>());
    }

    [Fact]
    public async Task WhenTheHeadPipelineRanOnAnotherCommit_Fails()
    {
        // Arrange
        using FakeHandler handler = new(HttpStatusCode.OK, MergeRequest);
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, MergeRequestUrl, "1111111111111111111111111111111111111111", TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Failure>().Error.Code.ShouldBe(PipelineErrors.OtherCommitCode);
    }

    [Fact]
    public async Task WhenTheMergeRequestHasNoHeadPipeline_Fails()
    {
        // Arrange
        using FakeHandler handler = new(HttpStatusCode.OK, """{ "iid": 7, "state": "opened", "head_pipeline": null }""");
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, MergeRequestUrl, headCommit: null, TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<PipelineResults>.Failure>().Error.Code.ShouldBe(PipelineErrors.NoPipelineCode);
    }

    [Fact]
    public async Task WhenMoreJobsThanTheCapRan_ReadsFailedJobsFirstAndListsTheRestOmitted()
    {
        // Arrange
        // Twenty-one passed jobs, then one failed job, in the documented jobs shape cut to four fields.
        string jobs = "[" + string.Join(",", Enumerable.Range(1, 22).Select(id => string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"id":{{id}},"name":"job-{{id}}","status":"{{(id == 22 ? "failed" : "success")}}","web_url":"https://example.com/foo/bar/-/jobs/{{id}}"}"""))) + "]";
        using FakeHandler handler = new FakeHandler(HttpStatusCode.OK, MergeRequest)
            .WithRoute($"/pipelines/{GitLabJobsByPipelineExample.PipelineId}/jobs", HttpStatusCode.OK, jobs)
            .WithRoute("/trace", HttpStatusCode.OK, "log");
        (PipelineResultQueries sut, MonitoredRepositoryId repositoryId) = await ArrangeAsync(handler);

        // Act
        Result<PipelineResults> result = await sut.GetPipelineResultsAsync(
            repositoryId, MergeRequestUrl, PipelineSha, TestContext.Current.CancellationToken);

        // Assert
        PipelineResults pipeline = result.ShouldBeOfType<Result<PipelineResults>.Success>().Value;
        pipeline.ShouldSatisfyAllConditions(
            () => pipeline.Jobs.Count.ShouldBe(22),
            () => pipeline.Jobs.Count(job => job.Log is PipelineJobLogResult.Excerpt).ShouldBe(PipelineJobLogResult.MaxExcerptsPerPipeline),
            () => pipeline.Jobs[21].Log.ShouldBeOfType<PipelineJobLogResult.Excerpt>(),
            () => pipeline.Jobs.Where(job => job.Log is PipelineJobLogResult.OmittedByCap).Select(job => job.Name)
                .ShouldBe(["job-20", "job-21"]));
    }

    private sealed class SingleProviderFactory(IIssueProvider provider) : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) => provider;
    }
}
