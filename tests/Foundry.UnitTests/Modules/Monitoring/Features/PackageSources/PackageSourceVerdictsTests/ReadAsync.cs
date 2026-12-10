using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.PackageSources.Probing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.PackageSources.PackageSourceVerdictsTests;

public sealed class ReadAsync : IAsyncDisposable
{
    private const string SourceUrl = "https://gitlab.com/api/v4/groups/7/-/packages/nuget/index.json";

    private readonly SqliteConnection _connection;

    public ReadAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        using FoundryDbContext context = NewContext();
        context.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync() => await _connection.DisposeAsync();

    private FoundryDbContext NewContext() =>
        new(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task WhenTheSourceWasProbedWithTheCredential_ReturnsTheStoredVerdict()
    {
        // Arrange
        ProbeCredential account = new ProbeCredential.Account(CredentialId.New());
        await using (FoundryDbContext seed = NewContext())
        {
            PackageSource source = PackageSource.Create(new Uri(SourceUrl));
            source.RecordProbe(
                account,
                1,
                new PackageSourceVerdict.Unreadable(403, "search returned 403"),
                new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.Zero));
            seed.Add(source);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using FoundryDbContext context = NewContext();

        // Act
        PackageSourceReading reading = await new PackageSourceVerdicts(context)
            .ReadAsync(new Uri(SourceUrl), account, TestContext.Current.CancellationToken);

        // Assert
        reading.ShouldBe(new PackageSourceReading(new PackageSourceVerdict.Unreadable(403, "search returned 403"), Unreachable: null));
    }

    [Fact]
    public async Task WhenTheSourceIsNotStored_ReturnsUnchecked()
    {
        // Arrange
        await using FoundryDbContext context = NewContext();

        // Act
        PackageSourceReading reading = await new PackageSourceVerdicts(context)
            .ReadAsync(new Uri(SourceUrl), new ProbeCredential.Anonymous(), TestContext.Current.CancellationToken);

        // Assert
        reading.ShouldSatisfyAllConditions(
            () => reading.Verdict.ShouldBeOfType<PackageSourceVerdict.Unchecked>(),
            () => reading.Unreachable.ShouldBeNull());
    }

    [Fact]
    public async Task WhenAReadableSourceCameBackUnreachable_ReturnsReadableWithTheStoredSinceAsItsGrace()
    {
        // Arrange
        ProbeCredential account = new ProbeCredential.Account(CredentialId.New());
        DateTimeOffset since = new(2026, 12, 10, 15, 35, 0, TimeSpan.Zero);
        await using (FoundryDbContext seed = NewContext())
        {
            PackageSource source = PackageSource.Create(new Uri(SourceUrl));
            source.RecordProbe(account, 1, new PackageSourceVerdict.Readable(), since.AddMinutes(-30));
            source.RecordProbe(account, 1, new PackageSourceCheckResult.Unreachable(null, "probe timed out"), since);
            seed.Add(source);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using FoundryDbContext context = NewContext();

        // Act
        PackageSourceReading reading = await new PackageSourceVerdicts(context)
            .ReadAsync(new Uri(SourceUrl), account, TestContext.Current.CancellationToken);

        // Assert
        reading.ShouldSatisfyAllConditions(
            () => reading.Verdict.ShouldBe(new PackageSourceVerdict.Readable()),
            () => reading.Grace.ShouldBe(new PackageSourceUnreachable(since, "probe timed out")));
    }

    [Fact]
    public async Task WhenANeverAnsweredSourceCameBackUnreachable_ReturnsUncheckedWithoutAGrace()
    {
        // Arrange
        ProbeCredential account = new ProbeCredential.Account(CredentialId.New());
        DateTimeOffset since = new(2026, 12, 10, 15, 35, 0, TimeSpan.Zero);
        await using (FoundryDbContext seed = NewContext())
        {
            PackageSource source = PackageSource.Create(new Uri(SourceUrl));
            source.RecordProbe(account, 1, new PackageSourceCheckResult.Unreachable(503, "service index returned 503"), since);
            seed.Add(source);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using FoundryDbContext context = NewContext();

        // Act
        PackageSourceReading reading = await new PackageSourceVerdicts(context)
            .ReadAsync(new Uri(SourceUrl), account, TestContext.Current.CancellationToken);

        // Assert
        reading.ShouldSatisfyAllConditions(
            () => reading.Verdict.ShouldBe(new PackageSourceVerdict.Unchecked()),
            () => reading.Unreachable.ShouldBe(new PackageSourceUnreachable(since, "service index returned 503")),
            () => reading.Grace.ShouldBeNull());
    }
}
