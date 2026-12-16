using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Settings.Domain.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Endpoints.FileSuggestionIssueTests;

/// <summary>
/// The issue preview and filing endpoints through real wiring: the repository a suggestion files to is resolved from the
/// monitored repositories and the Foundry repository setting, and every refusal answers 409 with its reason.
/// </summary>
public sealed class WhenRequested : IAsyncDisposable
{
    private static readonly DateTimeOffset RaisedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;
    private int _nextPosition;

    public WhenRequested()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task WhenTheSuggestionIsUnknown_PreviewAndFilingReturnNotFound()
    {
        // Act
        HttpResponseMessage preview = await GetPreviewAsync(Guid.NewGuid());
        HttpResponseMessage filing = await PostIssueAsync(Guid.NewGuid());

        // Assert
        (preview.StatusCode, filing.StatusCode).ShouldBe((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task WhenAnEligibleRepositoryIsTargeted_PreviewReturnsTheComposedIssue()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid suggestionId = await SeedSuggestionAsync(repository.Id.Value);

        // Act
        HttpResponseMessage response = await GetPreviewAsync(suggestionId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        body.RootElement.ShouldSatisfyAllConditions(
            root => root.GetProperty("title").GetString().ShouldBe("Name the test command in the issue template"),
            root => root.GetProperty("body").GetString()!.ShouldStartWith("## Summary"));
    }

    [Fact]
    public async Task WhenTheSummaryNamesARemovedRepository_PreviewLeavesItsSlugOut()
    {
        // Arrange
        MonitoredRepository foundry = await SeedRepositoryAsync("owner/foundry");
        await SetFoundryRepositoryAsync(foundry.Id.Value);
        MonitoredRepository customer = await SeedRepositoryAsync("customer/private-app");
        await RemoveAsync(customer.Id);
        Guid suggestionId = await SeedSuggestionAsync(target: null, summary: "Runs on customer/private-app guess the test command.");

        // Act
        HttpResponseMessage response = await GetPreviewAsync(suggestionId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        string preview = body.RootElement.GetProperty("body").GetString()!;
        preview.ShouldSatisfyAllConditions(
            () => preview.ShouldNotContain("customer/private-app", Case.Insensitive),
            () => preview.ShouldContain("Runs on a monitored repository guess the test command."));
    }

    [Fact]
    public async Task WhenFilingIsRequested_ReturnsAcceptedAndTheStatusIsRequested()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid suggestionId = await SeedSuggestionAsync(repository.Id.Value);

        // Act
        HttpResponseMessage response = await PostIssueAsync(suggestionId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await GetFilingStatusAsync(suggestionId)).ShouldBe("requested");
    }

    [Fact]
    public async Task WhenARequestIsPending_ASecondRequestReturnsConflict()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid suggestionId = await SeedSuggestionAsync(repository.Id.Value);
        (await PostIssueAsync(suggestionId)).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Act
        HttpResponseMessage response = await PostIssueAsync(suggestionId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData(257, 10)]
    [InlineData(10, 20_001)]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    public async Task WhenTheSubmittedTextIsBlankOrTooLong_ReturnsBadRequest(int titleLength, int bodyLength)
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid suggestionId = await SeedSuggestionAsync(repository.Id.Value);

        // Act
        HttpResponseMessage response = await PostIssueAsync(suggestionId, new string('t', titleLength), new string('b', bodyLength));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task WhenTheSubmittedTextIsAtTheCaps_ReturnsAccepted()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid suggestionId = await SeedSuggestionAsync(repository.Id.Value);

        // Act
        HttpResponseMessage response = await PostIssueAsync(suggestionId, new string('t', 256), new string('b', 20_000));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task WhenNoFoundryRepositoryIsSet_AFoundryTargetIsRefusedWithTheReason()
    {
        // Arrange
        Guid suggestionId = await SeedSuggestionAsync(target: null);

        // Act & Assert
        await ShouldBeRefusedAsync(suggestionId, "No Foundry repository is set");
    }

    [Fact]
    public async Task WhenTheFoundryRepositoryWasRemoved_AFoundryTargetIsRefusedWithTheReason()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/foundry");
        await SetFoundryRepositoryAsync(repository.Id.Value);
        await RemoveAsync(repository.Id);
        Guid suggestionId = await SeedSuggestionAsync(target: null);

        // Act & Assert
        await ShouldBeRefusedAsync(suggestionId, "The Foundry repository is no longer monitored");
    }

    [Fact]
    public async Task WhenTheFoundryRepositoryIsMonitored_AFoundryTargetIsAccepted()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/foundry");
        await SetFoundryRepositoryAsync(repository.Id.Value);
        Guid suggestionId = await SeedSuggestionAsync(target: null);

        // Act
        HttpResponseMessage response = await PostIssueAsync(suggestionId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task WhenTheTargetRepositoryWasRemoved_FilingIsRefusedWithTheReason()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid suggestionId = await SeedSuggestionAsync(repository.Id.Value);
        await RemoveAsync(repository.Id);

        // Act & Assert
        await ShouldBeRefusedAsync(suggestionId, "The target repository is no longer monitored");
    }

    [Fact]
    public async Task WhenTheTargetRepositoryIsIneligible_FilingIsRefusedWithItsEligibility()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync(
            "owner/target",
            new RepositoryEligibility.Ineligible([EligibilityViolation.AllowForcePushes()]));
        Guid suggestionId = await SeedSuggestionAsync(repository.Id.Value);

        // Act & Assert
        await ShouldBeRefusedAsync(suggestionId, "The target repository is not eligible (eligibility: ineligible)");
    }

    [Fact]
    public async Task WhenARemovedTargetRepositoryIsReAdded_FilingWorksAgain()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync("owner/target");
        Guid suggestionId = await SeedSuggestionAsync(repository.Id.Value);
        await RemoveAsync(repository.Id);
        (await PostIssueAsync(suggestionId)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await RestoreAsync(repository.Id);

        // Act
        HttpResponseMessage response = await PostIssueAsync(suggestionId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    private async Task ShouldBeRefusedAsync(Guid suggestionId, string reason)
    {
        HttpResponseMessage preview = await GetPreviewAsync(suggestionId);
        HttpResponseMessage filing = await PostIssueAsync(suggestionId);

        preview.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        filing.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await DetailOfAsync(preview)).ShouldBe(reason);
        (await DetailOfAsync(filing)).ShouldBe(reason);
    }

    private static async Task<string?> DetailOfAsync(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return problem.RootElement.GetProperty("detail").GetString();
    }

    private Task<HttpResponseMessage> GetPreviewAsync(Guid suggestionId) =>
        _client.GetAsync(new Uri($"/api/suggestions/{suggestionId}/issue-preview", UriKind.Relative), Ct);

    private Task<HttpResponseMessage> PostIssueAsync(Guid suggestionId, string title = "Edited title", string body = "Edited body") =>
        _client.PostAsJsonAsync(new Uri($"/api/suggestions/{suggestionId}/issue", UriKind.Relative), new { title, body }, Ct);

    private async Task<string?> GetFilingStatusAsync(Guid suggestionId)
    {
        HttpResponseMessage response = await _client.GetAsync(new Uri($"/api/suggestions/{suggestionId}/issue", UriKind.Relative), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.GetProperty("status").GetString();
    }

    private async Task<MonitoredRepository> SeedRepositoryAsync(string slug, RepositoryEligibility? eligibility = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create(slug).ValueOrThrow(), "github.com", pollInterval: null, position: _nextPosition++).ValueOrThrow();
        repository.SetEligibility(eligibility ?? new RepositoryEligibility.Eligible());
        dbContext.Set<MonitoredRepository>().Add(repository);
        await dbContext.SaveChangesAsync(Ct);
        return repository;
    }

    private async Task SetFoundryRepositoryAsync(Guid repositoryId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateFoundryRepository(repositoryId);
        dbContext.Set<GlobalSettings>().Add(settings);
        await dbContext.SaveChangesAsync(Ct);
    }

    private async Task RemoveAsync(MonitoredRepositoryId repositoryId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        MonitoredRepository repository = await dbContext.Set<MonitoredRepository>().SingleAsync(r => r.Id == repositoryId, Ct);
        repository.Remove(DateTimeOffset.UtcNow).IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync(Ct);
    }

    private async Task RestoreAsync(MonitoredRepositoryId repositoryId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        MonitoredRepository repository = await dbContext.Set<MonitoredRepository>()
            .IgnoreQueryFilters()
            .SingleAsync(r => r.Id == repositoryId, Ct);
        repository.Restore(null, repository.Position, MonitoredRepository.DefaultMaxConcurrentWorkers, false, false, false, false)
            .IsSuccess.ShouldBeTrue();

        // The eligibility probe after a re-add finds the repository eligible again.
        repository.SetEligibility(new RepositoryEligibility.Eligible());
        await dbContext.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// Raises one suggestion through intake, citing an entry of the target repository when there is one, and opens it
    /// with a <c>holds</c> verdict.
    /// </summary>
    private async Task<Guid> SeedSuggestionAsync(Guid? target, string summary = "Runs guess the test command.")
    {
        MonitoredRepositoryId? repositoryId = target is { } id ? MonitoredRepositoryId.From(id) : null;
        MetricEntryId entryId = MetricEntryId.Create("e1").ValueOrThrow();
        MetricEntry entry = MetricEntry.Create(entryId, "runs that guessed the test command", 3m, 10m, [Guid.NewGuid()], repositoryId)
            .ValueOrThrow();
        SuggestionProposal proposal = new(
            repositoryId,
            "Name the test command in the issue template",
            summary,
            "Add a test command field.",
            ["The template has a test command field."],
            "feature",
            4,
            "S",
            "medium",
            ["e1"]);

        IntakeResult result = SuggestionIntake.TakeIn(
            new ImprovementVerdict([proposal], [], []),
            new IntakeContext(
                ImprovementRole.Postmortem,
                Guid.NewGuid(),
                [entry],
                new HashSet<SuggestionId>(),
                [],
                new Dictionary<Guid, DateTimeOffset>(),
                RaisedAt));
        Suggestion suggestion = result.Raised.ShouldHaveSingleItem();
        SuggestionVetting.Uphold(suggestion, RaisedAt);

        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        dbContext.Set<Suggestion>().Add(suggestion);
        await dbContext.SaveChangesAsync(Ct);
        return suggestion.Id.Value;
    }
}
