using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Restores;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestoreQueriesTests;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Restores.AllowRevertedFilesRequestedHandlerTests;

public sealed class HandleAsync : QueriesTestBase
{
    private const string PullRequest = "https://github.com/acme/widgets/pull/7";
    private const string Branch = "feat/42-add-font";
    private const string FontPath = "fonts/Archivo latin.woff2";
    private const string LogoPath = "img/logo.png";
    private const string FontBlob = "5555555555555555555555555555555555555555";
    private const string LogoBlob = "6666666666666666666666666666666666666666";
    private const string OldLogoBlob = "7777777777777777777777777777777777777777";
    private static readonly string FontSha256 = new('a', 64);
    private static readonly string LogoSha256 = new('b', 64);
    private static readonly CommitSha RunCommit = CommitSha.From("3333333333333333333333333333333333333333");
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private static readonly RevertedFile Font = new(
        FontPath,
        RevertedFileReason.Binary,
        88_120,
        new RevertedFileIdentity(FontBlob, FontSha256, "100644", restoredBlobId: null, RunCommit));

    private static readonly RevertedFile Logo = new(
        LogoPath,
        RevertedFileReason.Oversized,
        6_000_000,
        new RevertedFileIdentity(LogoBlob, LogoSha256, "100755", OldLogoBlob, RunCommit));

    private readonly CapturingIntegrationEventDispatcher _events = new();
    private readonly CapturingLogger<AllowRevertedFilesRequestedHandler> _logger = new();
    private readonly ServiceProvider _restorerServices = new ServiceCollection().BuildServiceProvider();

    private AllowRevertedFilesRequestedHandler Handler()
    {
        RevertedFileRestorer restorer = new(
            _restorerServices.GetRequiredService<IServiceScopeFactory>(),
            new DockerAvailabilityState(),
            NullLogger<RevertedFileRestorer>.Instance);
        return new AllowRevertedFilesRequestedHandler(
            Queries(),
            new RevertedFileRestoreRequests(DbContext, restorer, new FixedTime(Now)),
            _events,
            DbContext,
            new FixedTime(Now),
            _logger);
    }

    private static AllowRevertedFilesRequested Request(params string[] paths) =>
        new(RepositoryId, IssueNumber, Branch, Head.Value, paths);

    private async Task<List<PendingRestore>> RowsAsync()
    {
        DbContext.ChangeTracker.Clear();
        return await DbContext.Set<PendingRestore>().AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenEveryPathResolves_RecordsAPendingRestoreOfTheFilesTheRunRecordsIdentify()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Font, Logo));

        // Act
        await Handler().HandleAsync(Request(FontPath, LogoPath), TestContext.Current.CancellationToken);

        // Assert
        PendingRestore row = (await RowsAsync()).ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(
            () => row.Status.ShouldBe(PendingRestoreStatus.Pending),
            () => row.RepositoryId.ShouldBe(RepositoryId),
            () => row.IssueNumber.ShouldBe(IssueNumber),
            () => row.Branch.ShouldBe(BranchName.From(Branch)),
            () => row.ExpectedHead.ShouldBe(Head),
            () => row.Files.ShouldBe(
            [
                new RevertedFileRestoreFile(FontPath, FontBlob, FontSha256, "100644", restoredBlobId: null),
                new RevertedFileRestoreFile(LogoPath, LogoBlob, LogoSha256, "100755", OldLogoBlob),
            ]));
        _events.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAPathHasNoRecordedIdentity_RecordsARefusalNamingItAsBlobUnreachableAndRaisesTheOutcome()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Font, new RevertedFile(LogoPath, RevertedFileReason.Binary, 12)));

        // Act
        await Handler().HandleAsync(Request(FontPath, LogoPath), TestContext.Current.CancellationToken);

        // Assert
        RevertedFilesRestoreOutcome.Refused expected = new(
            [new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.BlobUnreachable, LogoPath)]);
        PendingRestore row = (await RowsAsync()).ShouldHaveSingleItem();
        row.ShouldSatisfyAllConditions(
            () => row.Status.ShouldBe(PendingRestoreStatus.Refused),
            () => row.Outcome.ShouldBe(expected),
            () => row.Files.ShouldBeEmpty(),
            () => row.CompletedAt.ShouldBe(Now));
        _events.DispatchedEvents.ShouldBe([new RevertedFilesRestoreCompleted(RepositoryId, IssueNumber, expected)]);
    }

    [Fact]
    public async Task WhenAPathCannotBeResolved_LogsAWarningNamingThePath()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Font));

        // Act
        await Handler().HandleAsync(Request(FontPath, LogoPath), TestContext.Current.CancellationToken);

        // Assert
        _logger.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning && entry.Message.Contains(LogoPath));
    }

    [Fact]
    public async Task WhenAPathCannotBeResolvedWhileARestoreIsPending_RecordsNothingNew()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Font));
        await Handler().HandleAsync(Request(FontPath), TestContext.Current.CancellationToken);

        // Act
        await Handler().HandleAsync(Request(FontPath, LogoPath), TestContext.Current.CancellationToken);

        // Assert
        (await RowsAsync()).ShouldHaveSingleItem().Status.ShouldBe(PendingRestoreStatus.Pending);
        _events.DispatchedEvents.ShouldBeEmpty();
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
