using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.IssueImages;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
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

namespace Foundry.UnitTests.Modules.Monitoring.Features.Providers.IssueImagesTests;

public sealed class DownloadIssueImagesAsync : IAsyncDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47];

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly ImageHostHandler _imageHost = new();
    private readonly IIssueImageQueries _sut;

    public DownloadIssueImagesAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();

        HttpClient apiClient = new(new FakeHandler(System.Net.HttpStatusCode.OK, "{}"));
        DefaultBranchCache cache = new(new MemoryCache(Options.Create(new MemoryCacheOptions())));
        IssueProviderFactory providerFactory = new(
            new GitHubHttpClient(apiClient, NullLogger<GitHubHttpClient>.Instance, cache, new InMemoryProviderRateBudget(), TimeProvider.System),
            new GitHubJobLogClient(apiClient),
            new GitLabHttpClient(apiClient, NullLogger<GitLabHttpClient>.Instance, cache, new InMemoryProviderRateBudget(), TimeProvider.System),
            new ActionableFeedbackPolicy(TimeProvider.System),
            WriteAccessFilters.Create(), WriteAccessFilters.CreateTextAcceptance());

        _sut = new IssueImageQueries(
            _dbContext,
            providerFactory,
            new CredentialResolver(_dbContext, NullLogger<CredentialResolver>.Instance),
            new IssueImageDownloader(new HttpClient(_imageHost)));
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
        _imageHost.Dispose();
    }

    private async Task<MonitoredRepositoryId> SeedRepoAsync()
    {
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("my-org").ValueOrThrow(),
            new IssuedToken("account-token", new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        credential.SetNamespaces([Namespace.Create("owner").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(credential);

        MonitoredRepository repo = MonitoredRepository.Create(RepositorySlug.Create("owner/repo").ValueOrThrow(), "github.com", null).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repo);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repo.Id;
    }

    private static string Upload(int n) => $"https://github.com/user-attachments/assets/{n}";

    [Fact]
    public async Task AnswersEachLinkInOrder_FetchingOnlyUploadsOnTheProvider()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync();
        _imageHost.Serve(Upload(1), "image/png", Png);

        // Act
        Result<IReadOnlyList<IssueImageDownload>> result = await _sut.DownloadIssueImagesAsync(
            repoId, ["https://example.com/shot.png", Upload(1)], TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<IssueImageDownload> downloads = result.ShouldBeOfType<Result<IReadOnlyList<IssueImageDownload>>.Success>().Value;
        downloads.ShouldSatisfyAllConditions(
            () => downloads.Count.ShouldBe(2),
            () => downloads[0].ShouldBe(new IssueImageDownload.NotAnUpload("https://example.com/shot.png")),
            () => downloads[1].ShouldBeOfType<IssueImageDownload.Downloaded>().Link.ShouldBe(Upload(1)),
            () => _imageHost.Requests.ShouldHaveSingleItem().RequestUri!.AbsoluteUri.ShouldBe(Upload(1)));
    }

    [Fact]
    public async Task WhenMoreThanTenUploadsAreLinked_FailsTheEleventhWithoutRequestingIt()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync();
        List<string> links = [.. Enumerable.Range(1, 11).Select(Upload)];
        foreach (string link in links)
        {
            _imageHost.Serve(link, "image/png", Png);
        }

        // Act
        Result<IReadOnlyList<IssueImageDownload>> result = await _sut.DownloadIssueImagesAsync(
            repoId, links, TestContext.Current.CancellationToken);

        // Assert
        IReadOnlyList<IssueImageDownload> downloads = result.ShouldBeOfType<Result<IReadOnlyList<IssueImageDownload>>.Success>().Value;
        downloads.ShouldSatisfyAllConditions(
            () => downloads.Take(10).ShouldAllBe(download => download is IssueImageDownload.Downloaded),
            () => downloads[10].ShouldBe(new IssueImageDownload.Failed(Upload(11), "more than 10 images in the run")),
            () => _imageHost.Requests.Count.ShouldBe(10));
    }

    [Fact]
    public async Task WhenTheRepositoryIsUnknown_Fails()
    {
        // Act
        Result<IReadOnlyList<IssueImageDownload>> result = await _sut.DownloadIssueImagesAsync(
            MonitoredRepositoryId.New(), [Upload(1)], TestContext.Current.CancellationToken);

        // Assert
        result.ShouldBeOfType<Result<IReadOnlyList<IssueImageDownload>>.Failure>().Error.Code
            .ShouldBe("PostExitProviderQueries.RepositoryNotFound");
    }
}
