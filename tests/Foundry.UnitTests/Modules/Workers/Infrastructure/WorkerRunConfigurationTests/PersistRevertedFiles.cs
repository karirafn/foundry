using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.WorkerRunConfigurationTests;

public sealed class PersistRevertedFiles : IAsyncDisposable
{
    private static readonly CommitSha Head = CommitSha.From("3333333333333333333333333333333333333333");

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public PersistRevertedFiles()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task ARevertedFileWithItsIdentity_RoundTrips()
    {
        // Arrange
        RevertedFile[] files =
        [
            new RevertedFile(
                "fonts/Archivo latin.woff2",
                RevertedFileReason.Binary,
                88_120,
                new RevertedFileIdentity(
                    "5555555555555555555555555555555555555555",
                    "7777777777777777777777777777777777777777777777777777777777777777",
                    "100755",
                    "6666666666666666666666666666666666666666",
                    Head)),
            new RevertedFile(
                "data/dump.sql",
                RevertedFileReason.Oversized,
                6_000_000,
                new RevertedFileIdentity(
                    "8888888888888888888888888888888888888888",
                    "9999999999999999999999999999999999999999999999999999999999999999",
                    "100644",
                    restoredBlobId: null,
                    Head)),
        ];
        WorkerRunId id = await SeedPublishedAsync(files);

        // Act
        WorkerRun reloaded = await ReloadAsync(id);

        // Assert
        reloaded.RevertedFiles.ShouldBe(files);
    }

    [Fact]
    public async Task ARevertedFileStoredWithoutTheIdentityFields_ReadsWithThemNull()
    {
        // Arrange
        WorkerRunId id = await SeedPublishedAsync([new RevertedFile("logo.png", RevertedFileReason.Binary, 12)]);
        string storedBeforeTheIdentity = """[{"path":"logo.png","reason":"binary","sizeBytes":12}]""";
        await _dbContext.Database.ExecuteSqlAsync(
            $"UPDATE worker_runs SET reverted_files = {storedBeforeTheIdentity}",
            TestContext.Current.CancellationToken);

        // Act
        WorkerRun reloaded = await ReloadAsync(id);

        // Assert
        RevertedFile file = reloaded.RevertedFiles.ShouldHaveSingleItem();
        file.ShouldSatisfyAllConditions(
            () => file.Path.ShouldBe("logo.png"),
            () => file.Reason.ShouldBe(RevertedFileReason.Binary),
            () => file.SizeBytes.ShouldBe(12),
            () => file.Identity.ShouldBeNull());
    }

    private async Task<WorkerRunId> SeedPublishedAsync(IReadOnlyList<RevertedFile> files)
    {
        PublishingRun publishing = PublishingRunFixture.Publishing();
        publishing.RecordPublished(new PublishResult.Published(Head, 1, ["feat: add font"], files, []), PublishingRunFixture.ExitedAt);
        _dbContext.Set<WorkerRun>().Add(publishing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return publishing.Id;
    }

    private async Task<WorkerRun> ReloadAsync(WorkerRunId id) =>
        (await _dbContext.Set<WorkerRun>().FindAsync([id], TestContext.Current.CancellationToken)).ShouldNotBeNull();
}
