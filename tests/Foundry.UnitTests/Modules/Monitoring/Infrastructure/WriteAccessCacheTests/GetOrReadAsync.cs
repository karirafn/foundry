using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Shared;
using Foundry.Testing;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.WriteAccessCacheTests;

public sealed class GetOrReadAsync
{
    private static readonly Uri GitHubApi = new("https://api.github.com");
    private static readonly RepositorySlug Slug = RepositorySlug.Create("owner/repo").ValueOrThrow();

    private sealed class SteppingClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private readonly SteppingClock _clock = new();
    private readonly WriteAccessCache _sut;
    private int _reads;

    public GetOrReadAsync()
    {
        _sut = new WriteAccessCache(new MemoryCache(Options.Create(new MemoryCacheOptions { Clock = _clock })));
    }

    private Task<Result<bool>> ReadAccessAsync(bool hasWriteAccess, string author = "alice", RepositorySlug? slug = null) =>
        _sut.GetOrReadWriteAccessAsync(GitHubApi, slug ?? Slug, author, () =>
        {
            _reads++;
            return Task.FromResult(Result<bool>.Ok(hasWriteAccess));
        });

    private Task<Result<RepositoryVisibility>> ReadVisibilityAsync() =>
        _sut.GetOrReadVisibilityAsync(GitHubApi, Slug, () =>
        {
            _reads++;
            return Task.FromResult(Result<RepositoryVisibility>.Ok(RepositoryVisibility.Public));
        });

    [Fact]
    public async Task WhenWriteAccessWasReadUnderTenMinutesAgo_ReusesTheAnswer()
    {
        // Arrange
        await ReadAccessAsync(hasWriteAccess: true);
        _clock.UtcNow += TimeSpan.FromMinutes(9);

        // Act
        Result<bool> result = await ReadAccessAsync(hasWriteAccess: false);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeTrue(),
            () => _reads.ShouldBe(1));
    }

    [Fact]
    public async Task WhenWriteAccessWasReadTenMinutesAgo_ReadsAgain()
    {
        // Arrange
        await ReadAccessAsync(hasWriteAccess: true);
        _clock.UtcNow += TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1);

        // Act
        Result<bool> result = await ReadAccessAsync(hasWriteAccess: false);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeFalse(),
            () => _reads.ShouldBe(2));
    }

    [Fact]
    public async Task WhenNoWriteAccessWasReadOverAMinuteAgo_ReadsAgain()
    {
        // Arrange
        await ReadAccessAsync(hasWriteAccess: false);
        _clock.UtcNow += TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1);

        // Act
        Result<bool> result = await ReadAccessAsync(hasWriteAccess: true);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeTrue(),
            () => _reads.ShouldBe(2));
    }

    [Fact]
    public async Task WhenNoWriteAccessWasReadUnderAMinuteAgo_ReusesTheAnswer()
    {
        // Arrange
        await ReadAccessAsync(hasWriteAccess: false);
        _clock.UtcNow += TimeSpan.FromSeconds(59);

        // Act
        Result<bool> result = await ReadAccessAsync(hasWriteAccess: true);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeFalse(),
            () => _reads.ShouldBe(1));
    }

    [Fact]
    public async Task WhenTheLookupFailed_CachesNothing()
    {
        // Arrange
        await _sut.GetOrReadWriteAccessAsync(GitHubApi, Slug, "alice", () =>
            Task.FromResult(Result<bool>.Fail(new Error("Test.Failed", "failed") { Kind = ErrorKind.Transient })));

        // Act
        Result<bool> result = await ReadAccessAsync(hasWriteAccess: true);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeTrue(),
            () => _reads.ShouldBe(1));
    }

    [Fact]
    public async Task WhenTheVisibilityWasReadUnderTenMinutesAgo_ReusesItAndReadsAgainAfter()
    {
        // Arrange
        await ReadVisibilityAsync();
        _clock.UtcNow += TimeSpan.FromMinutes(9);
        await ReadVisibilityAsync();
        int readsWithinTenMinutes = _reads;
        _clock.UtcNow += TimeSpan.FromMinutes(2);

        // Act
        await ReadVisibilityAsync();

        // Assert
        _reads.ShouldSatisfyAllConditions(
            () => readsWithinTenMinutes.ShouldBe(1),
            () => _reads.ShouldBe(2));
    }

    [Fact]
    public async Task WhenTheSameAuthorIsReadForAnotherHost_ReadsAgain()
    {
        // Arrange
        await ReadAccessAsync(hasWriteAccess: true);

        // Act
        await _sut.GetOrReadWriteAccessAsync(new Uri("https://github.example.com/api/v3"), Slug, "alice", () =>
        {
            _reads++;
            return Task.FromResult(Result<bool>.Ok(false));
        });

        // Assert
        _reads.ShouldBe(2);
    }
}
