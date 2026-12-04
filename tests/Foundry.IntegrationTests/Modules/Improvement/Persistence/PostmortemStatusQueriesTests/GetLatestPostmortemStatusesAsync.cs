using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Persistence.PostmortemStatusQueriesTests;

public sealed class GetLatestPostmortemStatusesAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset FinishedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly FoundryWebAppFactory _factory;

    public GetLatestPostmortemStatusesAsync()
    {
        _factory = new FoundryWebAppFactory();
        _ = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ForSeveralIssues_ReturnsEachOnesLatestRecordInOneQuery()
    {
        // Arrange
        Guid reopened = Guid.NewGuid();
        Guid skipped = Guid.NewGuid();
        Guid failed = Guid.NewGuid();
        Postmortem earlier = Postmortem.Request(PostmortemId.New(), reopened, Guid.NewGuid(), FinishedAt);
        earlier.Complete(Guid.NewGuid());
        Postmortem failedRecord = Postmortem.Request(PostmortemId.New(), failed, Guid.NewGuid(), FinishedAt);
        failedRecord.Fail(Guid.NewGuid(), "timed_out");
        await StoreAsync(
            earlier,
            Postmortem.Request(PostmortemId.New(), reopened, Guid.NewGuid(), FinishedAt.AddDays(1)),
            Postmortem.Skip(PostmortemId.New(), skipped, Guid.NewGuid(), FinishedAt, PostmortemSkippedReason.NoFriction),
            failedRecord);

        // Act
        IReadOnlyDictionary<Guid, PostmortemStatusInfo> statuses = await QueryAsync([reopened, skipped, failed]);

        // Assert
        statuses.ShouldSatisfyAllConditions(
            () => statuses.Count.ShouldBe(3),
            () => statuses[reopened].ShouldBe(new PostmortemStatusInfo("requested", null, null, FinishedAt.AddDays(1))),
            () => statuses[skipped].ShouldBe(new PostmortemStatusInfo("skipped", "no_friction", null, FinishedAt)),
            () => statuses[failed].ShouldBe(new PostmortemStatusInfo("failed", null, "timed_out", FinishedAt)));
    }

    [Fact]
    public async Task ForAnIssueWithNoRecord_ReturnsNoKey()
    {
        // Arrange
        Guid recorded = Guid.NewGuid();
        await StoreAsync(Postmortem.Request(PostmortemId.New(), recorded, Guid.NewGuid(), FinishedAt));
        Guid unrecorded = Guid.NewGuid();

        // Act
        IReadOnlyDictionary<Guid, PostmortemStatusInfo> statuses = await QueryAsync([recorded, unrecorded]);

        // Assert
        statuses.Keys.ShouldBe([recorded]);
    }

    private async Task StoreAsync(params Postmortem[] postmortems)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
        db.Set<Postmortem>().AddRange(postmortems);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<IReadOnlyDictionary<Guid, PostmortemStatusInfo>> QueryAsync(IReadOnlyCollection<Guid> issueIds)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IPostmortemStatusQueries queries = scope.ServiceProvider.GetRequiredService<IPostmortemStatusQueries>();
        return await queries.GetLatestPostmortemStatusesAsync(issueIds, TestContext.Current.CancellationToken);
    }
}
