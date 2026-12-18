using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestoreQueriesTests;

public sealed class GetOffersAsync : QueriesTestBase
{
    private const string PullRequest = "https://github.com/acme/widgets/pull/7";
    private const string FontPath = "fonts/Archivo latin.woff2";
    private const string FontBlob = "5555555555555555555555555555555555555555";
    private const string NewerFontBlob = "8888888888888888888888888888888888888888";
    private const string LogoBlob = "6666666666666666666666666666666666666666";
    private const string OldLogoBlob = "7777777777777777777777777777777777777777";
    private static readonly string FontSha256 = new('a', 64);
    private static readonly string NewerFontSha256 = new('c', 64);
    private static readonly string LogoSha256 = new('b', 64);
    private static readonly CommitSha RunCommit = CommitSha.From("3333333333333333333333333333333333333333");
    private static readonly CommitSha NewerRunCommit = CommitSha.From("9999999999999999999999999999999999999999");

    private static RevertedFile Font(string blob = FontBlob, string? sha256 = null, CommitSha? commit = null) => new(
        FontPath,
        RevertedFileReason.Binary,
        88_120,
        new RevertedFileIdentity(blob, sha256 ?? FontSha256, "100644", restoredBlobId: null, commit ?? RunCommit));

    private static readonly RevertedFile Logo = new(
        "img/logo.png",
        RevertedFileReason.Oversized,
        6_000_000,
        new RevertedFileIdentity(LogoBlob, LogoSha256, "100755", OldLogoBlob, RunCommit));

    [Fact]
    public async Task EachRequestedPathTheIssuesRunReverted_IsOfferedWithItsIdentityAndALinkAtTheRunCommit()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Font(), Logo));

        // Act
        IReadOnlyList<RevertedFileOffer> offers = await Queries().GetOffersAsync(
            RepositoryId,
            IssueNumber,
            [FontPath, "img/logo.png"],
            TestContext.Current.CancellationToken);

        // Assert
        offers.ShouldBe(
        [
            new RevertedFileOffer(
                FontPath,
                "binary",
                88_120,
                FontSha256,
                FontBlob,
                "100644",
                RestoredBlobId: null,
                $"https://github.com/acme/widgets/blob/{RunCommit.Value}/fonts/Archivo%20latin.woff2"),
            new RevertedFileOffer(
                "img/logo.png",
                "oversized",
                6_000_000,
                LogoSha256,
                LogoBlob,
                "100755",
                OldLogoBlob,
                $"https://github.com/acme/widgets/blob/{RunCommit.Value}/img/logo.png"),
        ]);
    }

    [Fact]
    public async Task APathRevertedByTwoRuns_IsOfferedFromTheNewest()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Font()));
        await SaveAsync(RunReverting(Issue, PullRequest, Font(NewerFontBlob, NewerFontSha256, NewerRunCommit)));

        // Act
        IReadOnlyList<RevertedFileOffer> offers = await Queries().GetOffersAsync(
            RepositoryId,
            IssueNumber,
            [FontPath],
            TestContext.Current.CancellationToken);

        // Assert
        RevertedFileOffer offer = offers.ShouldHaveSingleItem();
        offer.ShouldSatisfyAllConditions(
            () => offer.BlobId.ShouldBe(NewerFontBlob),
            () => offer.Sha256.ShouldBe(NewerFontSha256));
    }

    [Fact]
    public async Task APathWhoseNewestRecordLacksTheIdentity_IsNotOffered()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Font()));
        await SaveAsync(RunReverting(Issue, PullRequest, new RevertedFile(FontPath, RevertedFileReason.Binary, 88_120)));

        // Act
        IReadOnlyList<RevertedFileOffer> offers = await Queries().GetOffersAsync(
            RepositoryId,
            IssueNumber,
            [FontPath],
            TestContext.Current.CancellationToken);

        // Assert
        offers.ShouldBeEmpty();
    }

    [Fact]
    public async Task APathNoRunOfTheIssueReverted_IsNotOffered()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Logo));
        await SaveAsync(RunReverting(IssueId.New(), PullRequest, Font()));

        // Act
        IReadOnlyList<RevertedFileOffer> offers = await Queries().GetOffersAsync(
            RepositoryId,
            IssueNumber,
            [FontPath],
            TestContext.Current.CancellationToken);

        // Assert
        offers.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARunWithNoPullRequest_OffersTheFileWithNoLink()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, pullRequestUrl: null, Font()));

        // Act
        IReadOnlyList<RevertedFileOffer> offers = await Queries().GetOffersAsync(
            RepositoryId,
            IssueNumber,
            [FontPath],
            TestContext.Current.CancellationToken);

        // Assert
        offers.ShouldHaveSingleItem().FileUrl.ShouldBeNull();
    }

    [Fact]
    public async Task AnIssueFoundryDoesNotTrack_OffersNothing()
    {
        // Arrange
        await SaveAsync(RunReverting(Issue, PullRequest, Font()));

        // Act
        IReadOnlyList<RevertedFileOffer> offers = await Queries().GetOffersAsync(
            RepositoryId,
            IssueNumber + 1,
            [FontPath],
            TestContext.Current.CancellationToken);

        // Assert
        offers.ShouldBeEmpty();
    }
}
