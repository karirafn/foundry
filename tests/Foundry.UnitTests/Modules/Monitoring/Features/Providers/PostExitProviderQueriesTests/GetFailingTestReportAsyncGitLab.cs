using System.Net;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure;
using Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabHttpClientTests;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Providers.PostExitProviderQueriesTests;

public sealed class GetFailingTestReportAsyncGitLab : IAsyncDisposable
{

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly FakeHandler _handler;
    private readonly GitLabIssueProvider _provider;
    private readonly IFailingJobLogQueries _sut;

    public GetFailingTestReportAsyncGitLab()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();

        _handler = new FakeHandler(HttpStatusCode.NotFound, "{}")
            .WithRoute($"/jobs/{GitLabTestReportExample.JobId}", HttpStatusCode.OK, GitLabTestReportExample.Job)
            .WithRoute(
                $"/pipelines/{GitLabTestReportExample.PipelineId}/test_report",
                HttpStatusCode.OK,
                GitLabTestReportExample.FailedTestReport());

        GitLabHttpClient httpClient = new(
            new HttpClient(_handler),
            NullLogger<GitLabHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);
        _provider = new GitLabIssueProvider(
            httpClient,
            new ActionableFeedbackPolicy(TimeProvider.System),
            WriteAccessFilters.Create(),
            WriteAccessFilters.CreateTextAcceptance(),
            "glpat_token",
            new Uri("https://gitlab.com/api/v4"));

        _sut = new PostExitProviderQueries(
            _dbContext,
            new SingleProviderFactory(_provider),
            new CredentialResolver(_dbContext, NullLogger<CredentialResolver>.Instance));
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _handler.Dispose();
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenACheckIsAGitLabJob_ReturnsTheFailedTestsOfItsPipelinesReport()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = await SeedRepositoryAsync();
        FailingCheck check = new("Secure", "failed", $"https://gitlab.com/foo/bar/-/jobs/{GitLabTestReportExample.JobId}");

        // Act
        Result<CiTestReport> result = await _sut.GetFailingTestReportAsync(
            repositoryId,
            [new FailingCheck("codecov", "failure", "https://codecov.io/x"), check],
            TestContext.Current.CancellationToken);

        // Assert
        CiTestReport.Available report = result.ShouldBeOfType<Result<CiTestReport>.Success>().Value
            .ShouldBeOfType<CiTestReport.Available>();
        report.FailedTestsOf("Secure").ShouldHaveSingleItem().Name.ShouldBe("Security Reports can create an auto-remediation MR");
    }

    [Fact]
    public async Task WhenNoCheckIsAGitLabJob_ReturnsNotApplicableWithoutAProviderCall()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = await SeedRepositoryAsync();

        // Act
        Result<CiTestReport> result = await _sut.GetFailingTestReportAsync(
            repositoryId,
            [new FailingCheck("codecov", "failure", "https://codecov.io/x"), new FailingCheck("ci/status", "failure", null)],
            TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<CiTestReport>.Success>().Value.ShouldBeOfType<CiTestReport.NotApplicable>();
        _handler.AllRequests.ShouldBeEmpty();
    }

    private async Task<MonitoredRepositoryId> SeedRepositoryAsync()
    {
        GitLabCredential credential = GitLabCredential.Create(AccountName.Create("my-gitlab").ValueOrThrow(), new IssuedToken("glpat_token", new TokenExpiry.NotChecked()), BaseUrl.Create("https://gitlab.com").ValueOrThrow());
        credential.SetNamespaces([Namespace.Create("foo").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(credential);
        MonitoredRepository repo = MonitoredRepository.Create(RepositorySlug.Create("foo/bar").ValueOrThrow(), "gitlab.com", null).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repo);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repo.Id;
    }

    private sealed class SingleProviderFactory(IIssueProvider provider) : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) => provider;
    }
}
