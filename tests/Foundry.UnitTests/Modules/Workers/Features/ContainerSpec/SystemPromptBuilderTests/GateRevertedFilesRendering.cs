using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.ContainerSpec.SystemPromptBuilderTests;

public sealed class GateRevertedFilesRendering
{
    private const string BranchName = "feat/42-add-font";
    private const string PullRequestUrl = "https://github.com/acme/app/pull/7";

    private static readonly IssueContent Issue = new("Add font", "Ship the brand font.", [], SpecHashFixtures.Any);

    private static readonly IReadOnlyList<RevertedFile> Reverted =
    [
        new("src/fonts/brand.woff2", RevertedFileReason.Binary, 48_213),
        new("data/dump.sql", RevertedFileReason.Oversized, 9_000_000),
    ];

    public static TheoryData<RevisionTrigger> Triggers() =>
    [
        new RevisionTrigger.ReviewFeedback([new ReviewComment("Please add a test.")], 0, NewestConsumedCommentAt: null),
        new RevisionTrigger.ReviewFindings([], [], ReviewTestsAssessment.Adequate, "Covered."),
        new RevisionTrigger.FailedChecks([]),
        new RevisionTrigger.RebaseConflict(),
        new RevisionTrigger.InputProvided(),
        new RevisionTrigger.SpecChanged(),
    ];

    [Theory]
    [MemberData(nameof(Triggers))]
    public void ARevisionOfAnIssueWithRevertedFiles_ListsEachPathWithItsReasonAfterThePublishingSection(RevisionTrigger trigger)
    {
        // Act
        string prompt = Build(new DispatchContext.Revision(BranchName, PullRequestUrl, trigger), Reverted);

        // Assert
        string section = SystemPromptBuilder.GateRevertedFilesHeading + "\n\n"
            + SystemPromptBuilder.GateRevertedFilesUseText + "\n\n"
            + "- src/fonts/brand.woff2 (binary)\n"
            + "- data/dump.sql (larger than 5 MiB)";
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldContain(section),
            () => prompt.IndexOf(section, StringComparison.Ordinal)
                .ShouldBeGreaterThan(prompt.IndexOf(SystemPromptBuilder.PublishingSectionMarker, StringComparison.Ordinal)));
    }

    [Fact]
    public void TheUseText_SaysNeverToCommitTheFilesAgainAndToCarryTheirAttentionItems()
    {
        // Act
        string useText = SystemPromptBuilder.GateRevertedFilesUseText;

        // Assert
        useText.ShouldSatisfyAllConditions(
            () => useText.ShouldContain("Never commit these files again"),
            () => useText.ShouldContain("`- [ ] A person commits <path> before merge`"));
    }

    [Fact]
    public void ARevisionWithNoRevertedFiles_HasNoSection()
    {
        // Act
        string prompt = Build(
            new DispatchContext.Revision(BranchName, PullRequestUrl, new RevisionTrigger.InputProvided()),
            revertedFiles: []);

        // Assert
        prompt.ShouldNotContain(SystemPromptBuilder.GateRevertedFilesHeading);
    }

    [Fact]
    public void AFreshRunGivenRevertedFiles_DoesNotListThem()
    {
        // Act
        string prompt = Build(new DispatchContext.Fresh(BranchName), Reverted);

        // Assert
        prompt.ShouldSatisfyAllConditions(
            () => prompt.ShouldNotContain(SystemPromptBuilder.GateRevertedFilesHeading),
            () => prompt.ShouldNotContain("- src/fonts/brand.woff2 (binary)"));
    }

    [Fact]
    public void APathHoldingPromptLikeText_IsEncodedAsData()
    {
        // Arrange
        RevertedFile file = new("a/<b>&c.png", RevertedFileReason.Binary, 10);

        // Act
        string prompt = Build(
            new DispatchContext.Revision(BranchName, PullRequestUrl, new RevisionTrigger.InputProvided()),
            [file]);

        // Assert
        prompt.ShouldContain("- a/&lt;b&gt;&amp;c.png (binary)");
    }

    private static string Build(DispatchContext context, IReadOnlyList<RevertedFile> revertedFiles) =>
        SystemPromptBuilder.Build(
                "Principles.",
                42,
                "You are implementing issue #{issueNumber}.\n\n{issueContent}",
                context,
                Issue,
                timeoutMinutes: 120,
                toolchain: ToolchainFixtures.With(docker: false, csharpLs: false),
                defaultBranchHead: CommitShaFixtures.DefaultBranchHead,
                revertedFiles: revertedFiles)
            .ShouldBeOfType<Result<string>.Success>().Value;
}
