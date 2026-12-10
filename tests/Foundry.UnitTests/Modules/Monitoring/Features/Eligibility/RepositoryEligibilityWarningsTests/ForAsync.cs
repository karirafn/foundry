using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Monitoring;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Eligibility.RepositoryEligibilityWarningsTests;

public sealed class ForAsync
{
    private const string GroupSourceUrl = "https://gitlab.com/api/v4/groups/7/-/packages/nuget/index.json";
    private const string OtherHostSourceUrl = "https://pkgs.example.com/feed/index.json";

    private static readonly DateTimeOffset Since = new(2026, 12, 10, 15, 35, 0, TimeSpan.Zero);

    private readonly GitLabCredential _account = GitLabCredential.Create(
        AccountName.Create("deploy-bot").ValueOrThrow(),
        new IssuedToken("unused-token", new TokenExpiry.NotChecked()),
        BaseUrl.Create("https://gitlab.com").ValueOrThrow());

    private static MonitoredRepository Repository(params string[] sourceUrls)
    {
        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create("group/app").ValueOrThrow(),
            "gitlab.com",
            pollInterval: null).ValueOrThrow();
        DeclaredPackageSource[] sources = sourceUrls
            .Select((url, index) => DeclaredPackageSource.Create($"source{index}", url).ValueOrThrow())
            .ToArray();
        repository.RecordRootListing(new RootNuGetConfig.Declared("sha", "<configuration />", sources), listingETag: null);
        return repository;
    }

    [Fact]
    public async Task WhenAReadableSourceIsUnreachable_WarnsWithSinceReasonAndBlocksAt()
    {
        // Arrange
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts().With(
            GroupSourceUrl,
            new ProbeCredential.Account(_account.Id),
            new PackageSourceVerdict.Readable(),
            new PackageSourceUnreachable(Since, "probe timed out"));
        RepositoryEligibilityWarnings sut = new(verdicts);

        // Act
        IReadOnlyList<EligibilityWarningInfo> warnings = await sut.ForAsync(
            Repository(GroupSourceUrl),
            _account,
            TestContext.Current.CancellationToken);

        // Assert
        warnings.ShouldBe([
            new EligibilityWarningInfo(
                $"package-source-unreachable-grace:{GroupSourceUrl}",
                $"The package source {GroupSourceUrl} is unreachable since 2026-12-10 15:35 UTC (probe timed out); "
                + "blocks dispatch at 2026-12-10 16:35 UTC if it continues."),
        ]);
    }

    [Fact]
    public async Task WhenASourceOnAnotherHostIsUnreachable_ReadsItAnonymously()
    {
        // Arrange
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts().With(
            OtherHostSourceUrl,
            new ProbeCredential.Anonymous(),
            new PackageSourceVerdict.Readable(),
            new PackageSourceUnreachable(Since, "service index returned 503"));
        RepositoryEligibilityWarnings sut = new(verdicts);

        // Act
        IReadOnlyList<EligibilityWarningInfo> warnings = await sut.ForAsync(
            Repository(OtherHostSourceUrl),
            _account,
            TestContext.Current.CancellationToken);

        // Assert
        warnings.ShouldHaveSingleItem().Rule.ShouldBe($"package-source-unreachable-grace:{OtherHostSourceUrl}");
    }

    [Fact]
    public async Task WhenTheStoredVerdictIsUnreadable_DoesNotWarn()
    {
        // Arrange
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts().With(
            GroupSourceUrl,
            new ProbeCredential.Account(_account.Id),
            new PackageSourceVerdict.Unreadable(null, "unreachable since 2026-12-10T15:35:00Z: probe timed out"),
            new PackageSourceUnreachable(Since, "probe timed out"));
        RepositoryEligibilityWarnings sut = new(verdicts);

        // Act
        IReadOnlyList<EligibilityWarningInfo> warnings = await sut.ForAsync(
            Repository(GroupSourceUrl),
            _account,
            TestContext.Current.CancellationToken);

        // Assert
        warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheSourceWasNeverAnswered_DoesNotWarn()
    {
        // Arrange
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts().With(
            GroupSourceUrl,
            new ProbeCredential.Account(_account.Id),
            new PackageSourceVerdict.Unchecked(),
            new PackageSourceUnreachable(Since, "probe timed out"));
        RepositoryEligibilityWarnings sut = new(verdicts);

        // Act
        IReadOnlyList<EligibilityWarningInfo> warnings = await sut.ForAsync(
            Repository(GroupSourceUrl),
            _account,
            TestContext.Current.CancellationToken);

        // Assert
        warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAReadableSourceAnswers_DoesNotWarn()
    {
        // Arrange
        StubPackageSourceVerdicts verdicts = new StubPackageSourceVerdicts().With(
            GroupSourceUrl,
            new ProbeCredential.Account(_account.Id),
            new PackageSourceVerdict.Readable());
        RepositoryEligibilityWarnings sut = new(verdicts);

        // Act
        IReadOnlyList<EligibilityWarningInfo> warnings = await sut.ForAsync(
            Repository(GroupSourceUrl),
            _account,
            TestContext.Current.CancellationToken);

        // Assert
        warnings.ShouldBeEmpty();
    }
}
