using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.IssueComposerTests;

public sealed class Compose
{
    private const string CustomerSlug = "acme/billing-service";
    private const string TranscriptExcerpt = "$ cat secrets.env # printed by the worker";

    private static readonly Guid FoundryRun = Guid.NewGuid();
    private static readonly Guid CustomerRun = Guid.NewGuid();
    private static readonly MonitoredRepositoryId CustomerRepository = MonitoredRepositoryId.New();

    [Fact]
    public void WhenComposed_UsesTheIssueFormatWithOneCheckboxPerCriterion()
    {
        // Arrange
        Suggestion suggestion = RaiseFoundry(criteria: ["Given a run, when it ends, then the command is named.", "Given no command, when triage reads it, then it asks."]);

        // Act
        IssueText text = ComposeOk(suggestion);

        // Assert
        text.ShouldSatisfyAllConditions(
            () => text.Title.ShouldBe("Name the test command"),
            () => text.Body.ShouldStartWith("## Summary\n\nRuns guess the test command.\n\nAdd a test command field.\n\n## Acceptance Criteria\n\n"),
            () => text.Body.ShouldContain("- [ ] Given a run, when it ends, then the command is named.\n- [ ] Given no command, when triage reads it, then it asks.\n"),
            () => text.Body.ShouldContain("\n## Type\n\nfeature\n\n## Notes\n\n"));
    }

    [Fact]
    public void WhenComposed_NotesHoldTheScoresTheFiguresTheRunIdsAndForFoundryTheFiles()
    {
        // Arrange
        Suggestion suggestion = RaiseFoundry();

        // Act
        string body = ComposeOk(suggestion).Body;

        // Assert
        body.ShouldSatisfyAllConditions(
            () => body.ShouldContain("- Benefit: 4 of 5\n- Effort: S\n- Confidence: medium\n"),
            () => body.ShouldContain("  - `e1`: 3 of 10\n"),
            () => body.ShouldContain($"- Sightings (Foundry run ids): {FoundryRun}\n"),
            () => body.ShouldEndWith("- Files:\n  - `docs/issue-template.md`"));
    }

    [Fact]
    public void WhenTheTargetIsFoundry_LeavesOutEntriesOfAMonitoredRepository()
    {
        // Arrange
        Suggestion suggestion = RaiseFoundry();

        // Act
        string body = ComposeOk(suggestion).Body;

        // Assert
        body.ShouldSatisfyAllConditions(
            () => body.ShouldNotContain("`e2`"),
            () => body.ShouldNotContain(CustomerRun.ToString()));
    }

    [Fact]
    public void WhenTheProseNamesAnotherRepositoryAndTheEvidenceHoldsAnExcerpt_TheirTextIsNotInThePreview()
    {
        // Arrange
        Suggestion suggestion = RaiseFoundry(
            title: $"Stop leaking {CustomerSlug} paths",
            summary: $"Runs on {CustomerSlug.ToUpperInvariant()} guess the test command.",
            change: $"See https://github.com/{CustomerSlug}/issues/4 for the pattern.",
            criteria: [$"Given {CustomerSlug}, when it runs, then it passes."]);

        // Act
        IssueText text = ComposeOk(suggestion, [CustomerSlug, "foundry-org/foundry"]);

        // Assert
        string all = text.Title + text.Body;
        all.ShouldSatisfyAllConditions(
            () => all.ShouldNotContain(CustomerSlug, Case.Insensitive),
            () => all.ShouldNotContain(TranscriptExcerpt),
            () => all.ShouldNotContain("definition of"),
            () => text.Title.ShouldBe($"Stop leaking {IssueComposer.SlugReplacement} paths"));
    }

    [Fact]
    public void WhenASlugIsPartOfALongerName_LeavesItAlone()
    {
        // Arrange
        Suggestion suggestion = RaiseFoundry(summary: "The acme/billing-service-v2 repository is fine.");

        // Act
        string body = ComposeOk(suggestion, [CustomerSlug]).Body;

        // Assert
        body.ShouldContain("acme/billing-service-v2");
    }

    [Fact]
    public void WhenTheTargetIsARepository_KeepsItsOwnEvidenceAndNamesNoFiles()
    {
        // Arrange
        MetricEntry own = Entry("e3", [CustomerRun], CustomerRepository);
        Suggestion suggestion = RaiseWith(
            Proposal(entryIds: ["e3"], target: CustomerRepository) with { Files = ["src/billing.cs"] },
            own);

        // Act
        string body = ComposeOk(suggestion).Body;

        // Assert
        body.ShouldSatisfyAllConditions(
            () => body.ShouldContain("  - `e3`: 3 of 10\n"),
            () => body.ShouldContain(CustomerRun.ToString()),
            () => body.ShouldNotContain("src/billing.cs"));
    }

    private static IssueText ComposeOk(Suggestion suggestion, IReadOnlyCollection<string>? otherSlugs = null) =>
        IssueComposer.Compose(suggestion, otherSlugs ?? []).ShouldBeOfType<Result<IssueText>.Success>().Value;

    private static Suggestion RaiseFoundry(
        string title = "Name the test command",
        string summary = "Runs guess the test command.",
        string change = "Add a test command field.",
        string[]? criteria = null)
    {
        SuggestionProposal proposal = new(
            null,
            title,
            summary,
            change,
            criteria ?? ["Given a run, when it ends, then the command is named."],
            "feature",
            4,
            "S",
            "medium",
            ["e1", "e2"],
            Files: ["docs/issue-template.md"]);

        MetricEntryId e2 = MetricEntryId.Create("e2").ShouldBeOfType<Result<MetricEntryId>.Success>().Value;
        MetricEntry customer = MetricEntry.Create(e2, TranscriptExcerpt, 1m, 4m, [CustomerRun], CustomerRepository)
            .ShouldBeOfType<Result<MetricEntry>.Success>().Value;

        return RaiseWith(proposal, Entry("e1", [FoundryRun]), customer);
    }

    private static Suggestion RaiseWith(SuggestionProposal proposal, params MetricEntry[] entries) =>
        TakeIn(ImprovementRole.Retrospective, Proposing(proposal), entries).Raised.ShouldHaveSingleItem();
}
