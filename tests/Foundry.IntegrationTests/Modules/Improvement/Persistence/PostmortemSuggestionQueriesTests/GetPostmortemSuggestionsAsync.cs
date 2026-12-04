using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Persistence.PostmortemSuggestionQueriesTests;

public sealed class GetPostmortemSuggestionsAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset RaisedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly FoundryWebAppFactory _factory;

    public GetPostmortemSuggestionsAsync()
    {
        _factory = new FoundryWebAppFactory();
        _ = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ReturnsTheSuggestionsForTheRepositoryAndFoundry_AndNotAnotherRepositorys()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Suggestion forFoundry = Raise(null);
        Suggestion forRepository = Raise(repositoryId);
        Suggestion forAnother = Raise(MonitoredRepositoryId.New());
        await StoreAsync(forFoundry, forRepository, forAnother);

        // Act
        IReadOnlyList<PostmortemSuggestionEntry> entries;
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            entries = await scope.ServiceProvider.GetRequiredService<IPostmortemSuggestionQueries>()
                .GetPostmortemSuggestionsAsync(repositoryId.Value, TestContext.Current.CancellationToken);
        }

        // Assert
        entries.Select(e => e.SuggestionId).ShouldBe([forFoundry.Id.Value, forRepository.Id.Value], ignoreOrder: true);
    }

    private static Suggestion Raise(MonitoredRepositoryId? target)
    {
        MetricEntry entry = MetricEntry.Create(MetricEntryId.Create("e1").ValueOrThrow(), "runs", 3m, 10m, [Guid.NewGuid()], target)
            .ValueOrThrow();
        IntakeResult result = SuggestionIntake.TakeIn(
            new ImprovementVerdict(
                [new SuggestionProposal(target, "Install the linter", "Runs guess the style.", "Add the linter.", ["Given a run, then it lints."], "feature", 4, "S", "medium", ["e1"])],
                [],
                []),
            new IntakeContext(
                ImprovementRole.Postmortem,
                Guid.NewGuid(),
                [entry],
                new HashSet<SuggestionId>(),
                [],
                new Dictionary<Guid, DateTimeOffset>(),
                RaisedAt));
        return result.Raised.ShouldHaveSingleItem();
    }

    private async Task StoreAsync(params Suggestion[] suggestions)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
        db.Set<Suggestion>().AddRange(suggestions);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
