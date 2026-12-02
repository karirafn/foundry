using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Providers.IssueFiling;
using Foundry.Modules.Monitoring.Features.SuggestionFiling;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.SuggestionFiling.SuggestionIssueRequestedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private static readonly Guid SuggestionId = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly FilingIssueProvider _provider = new();
    private readonly CapturingIntegrationEventDispatcher _dispatcher = new();
    private readonly SuggestionIssueRequestedHandler _sut;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();

        _sut = new SuggestionIssueRequestedHandler(
            _dbContext,
            new CredentialResolver(_dbContext, NullLogger<CredentialResolver>.Instance),
            new SingleIssueProviderFactory(_provider),
            _dispatcher);
    }

    public async ValueTask DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenNoIssueCarriesTheMarker_CreatesOneWithTheExistingLabelsAndTheBodyEndingInTheMarker()
    {
        // Arrange
        Guid repositoryId = await SeedRepoAsync();

        // Act
        await _sut.HandleAsync(Requested(repositoryId, ["foundry", "documentation"]), TestContext.Current.CancellationToken);

        // Assert
        SuggestionIssueFiled filed = _dispatcher.DispatchedEvents.ShouldHaveSingleItem().ShouldBeOfType<SuggestionIssueFiled>();
        _provider.ShouldSatisfyAllConditions(
            () => _provider.Calls.ShouldBe([
                $"search owner/repo <!-- foundry-suggestion:{SuggestionId} -->",
                "labels owner/repo",
                "create owner/repo Name the test command",
            ]),
            () => _provider.RequestedLabels.ShouldBe(["foundry"]),
            () => _provider.CreatedBody.ShouldBe($"## Summary\n\nBody\n\n<!-- foundry-suggestion:{SuggestionId} -->"),
            () => filed.ShouldBe(new SuggestionIssueFiled(SuggestionId, 31, "https://github.com/owner/repo/issues/31", TriggerLabelApplied: true)));
    }

    [Fact]
    public async Task WhenRedeliveredAfterTheIssueWasFiled_ReportsTheFoundIssueAndCreatesNone()
    {
        // Arrange
        Guid repositoryId = await SeedRepoAsync();
        _provider.SearchResult = Result<MarkerSearch>.Ok(
            new MarkerSearch.Found(new FiledIssue(29, "https://github.com/owner/repo/issues/29", ["foundry", "feature"])));

        // Act
        await _sut.HandleAsync(Requested(repositoryId), TestContext.Current.CancellationToken);

        // Assert
        _provider.Calls.ShouldNotContain(call => call.StartsWith("create", StringComparison.Ordinal));
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem().ShouldBe(
            new SuggestionIssueFiled(SuggestionId, 29, "https://github.com/owner/repo/issues/29", TriggerLabelApplied: true));
    }

    [Fact]
    public async Task WhenTheProviderDropsTheTriggerLabel_ReportsTheIssueAsFiledWithoutIt()
    {
        // Arrange
        Guid repositoryId = await SeedRepoAsync();
        _provider.AppliedLabels = [];

        // Act
        await _sut.HandleAsync(Requested(repositoryId), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem().ShouldBeOfType<SuggestionIssueFiled>()
            .TriggerLabelApplied.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheProviderFailsTransiently_ThrowsSoTheRelayRetries()
    {
        // Arrange
        Guid repositoryId = await SeedRepoAsync();
        _provider.CreateFailure = RunPublishingErrors.Transient("Creating an issue returned 502.");

        // Act & Assert
        await Should.ThrowAsync<InvalidOperationException>(
            () => _sut.HandleAsync(Requested(repositoryId), TestContext.Current.CancellationToken));
        _dispatcher.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheProviderRefusesTheIssue_ReportsTheFilingFailedWithItsReason()
    {
        // Arrange
        Guid repositoryId = await SeedRepoAsync();
        _provider.CreateFailure = RunPublishingErrors.Refused("Creating an issue on owner/repo returned 403.");

        // Act
        await _sut.HandleAsync(Requested(repositoryId), TestContext.Current.CancellationToken);

        // Assert
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem().ShouldBe(
            new SuggestionIssueFilingFailed(SuggestionId, "Creating an issue on owner/repo returned 403."));
    }

    [Fact]
    public async Task WhenTheRepositoryIsUnknown_ReportsTheFilingFailedWithoutCallingTheProvider()
    {
        // Act
        await _sut.HandleAsync(Requested(Guid.NewGuid()), TestContext.Current.CancellationToken);

        // Assert
        _provider.Calls.ShouldBeEmpty();
        _dispatcher.DispatchedEvents.ShouldHaveSingleItem().ShouldBeOfType<SuggestionIssueFilingFailed>();
    }

    private static SuggestionIssueRequested Requested(Guid repositoryId, IReadOnlyList<string>? labels = null) =>
        new(SuggestionId, repositoryId, "Name the test command", "## Summary\n\nBody", labels ?? ["foundry", "feature"]);

    private async Task<Guid> SeedRepoAsync()
    {
        GitHubCredential credential = GitHubCredential.Create(
            AccountName.Create("my-org").ValueOrThrow(),
            new IssuedToken(string.Concat("ghp", "_test_token"), new TokenExpiry.NotChecked()),
            BaseUrl.Create("https://github.com").ValueOrThrow());
        credential.SetNamespaces([Namespace.Create("owner").ValueOrThrow()]);
        _dbContext.Set<Credential>().Add(credential);

        MonitoredRepository repo = MonitoredRepository.Create(
            RepositorySlug.Create("owner/repo").ValueOrThrow(), "github.com", null).ValueOrThrow();
        _dbContext.Set<MonitoredRepository>().Add(repo);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return repo.Id.Value;
    }
}
