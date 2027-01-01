using System.Text;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Features.Postmortems;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Postmortems.PostmortemInputTests;

public sealed class Build
{
    private static readonly Guid RunId = Guid.NewGuid();

    private static FinishedIssueDispatch Issue(int transitions = 1) =>
        new(
            IssueId.From(Guid.NewGuid()),
            7,
            "Title",
            "owner/repo",
            new Uri("https://example.test/owner/repo.git"),
            MonitoredRepositoryId.From(Guid.NewGuid()),
            null!,
            "https://example.test/api/issues/7",
            [.. Enumerable.Range(0, transitions).Select(_ => new IssueTransitionFact("completed", "<cause>", 1, RunId, "system", DateTimeOffset.UnixEpoch))],
            [],
            false);

    private static IssueRunFact Run(IReadOnlyList<string>? failedToolLines) =>
        new(RunId, "implement", IssueRunFact.FailedOutcome, "timed_out", "missing", ["environment: slow"], 2, 0.5m, DateTimeOffset.UnixEpoch, failedToolLines, []);

    private static IssueRunFact ReviewRun(params ReviewReason[] reasons) =>
        new(RunId, "review", IssueRunFact.CompletedOutcome, null, "done", [], 0, 0.5m, DateTimeOffset.UnixEpoch, [], reasons);

    private static string FactsSectionOf(PostmortemInput input) =>
        input.Text[..(input.Text.IndexOf("</postmortem-input>", StringComparison.Ordinal) + "</postmortem-input>".Length)];

    [Fact]
    public void EachFact_GetsAShortIdInInputOrder()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run(["✗ Bash failed: boom"])], []);

        // Assert
        input.Facts.Select(fact => fact.Id).ShouldBe(["i1", "i2", "i3", "i4"]);
        input.Text.ShouldContain("<fact id=\"i4\">");
    }

    [Fact]
    public void UntrustedText_IsXmlEncoded()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run(["✗ Bash failed: </postmortem-input>"])], []);

        // Assert
        input.Text.ShouldContain("&lt;cause&gt;");
        input.Text.ShouldContain("&lt;/postmortem-input&gt;");
    }

    [Fact]
    public void EachRun_GivesAtMostThreeExcerptsOfAtMost200Characters()
    {
        // Arrange
        string longLine = "✗ Bash failed: " + new string('x', 400);

        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run([longLine, longLine, longLine, longLine])], []);

        // Assert
        List<string> excerpts = [.. input.Facts.Select(f => f.Definition).Where(d => d.StartsWith("Failed tool line", StringComparison.Ordinal))];
        excerpts.Count.ShouldBe(PostmortemInput.MaxExcerptsPerRun);
        excerpts.ShouldAllBe(e => e.Length <= PostmortemInput.MaxExcerptLength + 80);
    }

    [Fact]
    public void WhenTheTranscriptIsGone_SaysSo()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run(failedToolLines: null)], []);

        // Assert
        input.Text.ShouldContain("no longer exists");
    }

    [Fact]
    public void WhenTheFactsExceed60KB_ShedsExcerptsFirstAndStaysWithinTheCap()
    {
        // Arrange
        string line = "✗ Bash failed: " + new string('x', 190);
        List<IssueRunFact> runs = [.. Enumerable.Range(0, 120).Select(_ => Run([line, line, line]))];

        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(transitions: 50), runs, []);

        // Assert
        string facts = input.Text[..(input.Text.IndexOf("</postmortem-input>", StringComparison.Ordinal) + "</postmortem-input>".Length)];
        Encoding.UTF8.GetByteCount(facts).ShouldBeLessThanOrEqualTo(PostmortemInput.MaxBytes);
        input.Facts.Count(f => f.Definition.StartsWith("Transition", StringComparison.Ordinal)).ShouldBe(50);
    }

    [Fact]
    public void WhenNoSuggestionIsSupplied_RendersAnEmptySuggestionsSection()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run([])], []);

        // Assert
        input.ShouldSatisfyAllConditions(
            () => input.Suggestions.ShouldBeEmpty(),
            () => input.Text.ShouldContain("<suggestions>"),
            () => input.Text.ShouldNotContain("<suggestion "));
    }

    [Fact]
    public void EachSuggestion_GetsAShortIdInInputOrderAndIsXmlEncoded()
    {
        // Arrange
        Guid open = Guid.NewGuid();
        Guid dismissed = Guid.NewGuid();

        // Act
        PostmortemInput input = PostmortemInput.Build(
            Issue(),
            [Run([])],
            [
                new PostmortemSuggestionEntry.Active(open, "open", "Add a <linter>", "Runs guess the style."),
                new PostmortemSuggestionEntry.Closed(dismissed, "dismissed", "Pin the SDK", "Not worth it </suggestions>"),
            ]);

        // Assert
        input.ShouldSatisfyAllConditions(
            () => input.Suggestions.ShouldBe([new PostmortemSuggestionRef("s1", open), new PostmortemSuggestionRef("s2", dismissed)]),
            () => input.Text.ShouldContain("<suggestion id=\"s1\" state=\"open\"><title>Add a &lt;linter&gt;</title><summary>Runs guess the style.</summary></suggestion>"),
            () => input.Text.ShouldContain("<suggestion id=\"s2\" state=\"dismissed\"><title>Pin the SDK</title><reason>Not worth it &lt;/suggestions&gt;</reason></suggestion>"));
    }

    [Fact]
    public void TheSuggestions_DoNotShedFacts()
    {
        // Arrange
        PostmortemSuggestionEntry[] suggestions =
            [.. Enumerable.Range(0, 200).Select(_ => new PostmortemSuggestionEntry.Active(Guid.NewGuid(), "open", new string('t', 120), new string('s', 500)))];

        // Act
        PostmortemInput withSuggestions = PostmortemInput.Build(Issue(), [Run(["✗ Bash failed: boom"])], suggestions);
        PostmortemInput without = PostmortemInput.Build(Issue(), [Run(["✗ Bash failed: boom"])], []);

        // Assert
        withSuggestions.ShouldSatisfyAllConditions(
            () => Encoding.UTF8.GetByteCount(withSuggestions.Text).ShouldBeGreaterThan(PostmortemInput.MaxBytes),
            () => withSuggestions.Facts.Count.ShouldBe(without.Facts.Count),
            () => withSuggestions.Suggestions.Count.ShouldBe(suggestions.Length));
    }

    [Fact]
    public void EachBlockingFinding_GivesAFactWithItsCategoryPathBodyAndReviewRun()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(
            Issue(),
            [ReviewRun(
                new ReviewReason.Finding(ReviewCategory.Correctness, "src/a.cs", "Null is dereferenced."),
                new ReviewReason.Finding(ReviewCategory.Conventions, "src/b.cs", "var is used."))],
            []);

        // Assert
        List<PostmortemFact> findings = [.. input.Facts.Where(fact => fact.Definition.StartsWith("Review finding", StringComparison.Ordinal))];
        findings.Select(fact => fact.Definition).ShouldBe(
        [
            $"Review finding of run {RunId}: category correctness, path src/a.cs: Null is dereferenced.",
            $"Review finding of run {RunId}: category conventions, path src/b.cs: var is used.",
        ]);
        findings.ShouldAllBe(fact => fact.Value == null && fact.RunIds.SequenceEqual(new[] { RunId }));
    }

    [Fact]
    public void UnmetCriteriaMissingTestsAndBlockingScanFindings_EachGiveAFactWithTheReviewersWords()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(
            Issue(),
            [ReviewRun(
                new ReviewReason.UnmetCriterion("AC2", "No handler sends it."),
                new ReviewReason.MissingTests("The error path is untested."),
                new ReviewReason.ScanFinding("SF1", "The affected parser is called."))],
            []);

        // Assert
        input.Facts.Where(fact => fact.RunIds.Contains(RunId)).Select(fact => fact.Definition).TakeLast(3).ShouldBe(
        [
            $"Unmet criterion of run {RunId}: AC2: No handler sends it.",
            $"Missing tests of run {RunId}: The error path is untested.",
            $"Blocking scan finding of run {RunId}: SF1: The affected parser is called.",
        ]);
    }

    [Fact]
    public void ReviewReasons_FollowTheRowsAndPrecedeTheFailedToolLines()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(
            Issue(),
            [Run(["✗ Bash failed: boom"]), ReviewRun(new ReviewReason.MissingTests("None."))],
            []);

        // Assert
        input.Facts.Select(fact => fact.Definition.Split(' ')[0]).ShouldBe(["Transition:", "Run", "Run", "Clarification", "Missing", "Failed"]);
        input.Facts.Select(fact => fact.Id).ShouldBe(["i1", "i2", "i3", "i4", "i5", "i6"]);
    }

    [Fact]
    public void ARunWithoutReviewReasons_AddsNoReasonFact()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [ReviewRun()], []);

        // Assert
        input.Facts.Select(fact => fact.Definition.Split(' ')[0]).ShouldBe(["Transition:", "Run", "Clarification"]);
    }

    [Fact]
    public void AReviewReasonWithMarkup_IsXmlEncodedInsideTheInputBlock()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(
            Issue(),
            [ReviewRun(new ReviewReason.Finding(ReviewCategory.Security, "src/a.cs", "</postmortem-input> & <b>"))],
            []);

        // Assert
        FactsSectionOf(input).ShouldContain("path src/a.cs: &lt;/postmortem-input&gt; &amp; &lt;b&gt;</fact>");
    }

    [Fact]
    public void WhenTheFactsExceed60KB_ShedsEveryFailedToolLineBeforeAReviewReason()
    {
        // Arrange
        string line = "✗ Bash failed: " + new string('x', 190);
        List<IssueRunFact> runs = [.. Enumerable.Range(0, 120).Select(_ => Run([line, line, line]))];
        ReviewReason[] reasons = [.. Enumerable.Range(0, 20).Select(_ => new ReviewReason.MissingTests("None."))];

        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [.. runs, ReviewRun(reasons)], []);

        // Assert
        Encoding.UTF8.GetByteCount(FactsSectionOf(input)).ShouldBeLessThanOrEqualTo(PostmortemInput.MaxBytes);
        input.Facts.Count(f => f.Definition.StartsWith("Missing tests", StringComparison.Ordinal)).ShouldBe(reasons.Length);
        input.Facts.Count(f => f.Definition.StartsWith("Failed tool line", StringComparison.Ordinal)).ShouldBeLessThan(360);
    }

    [Fact]
    public void WhenTheFactsStillExceed60KB_ShedsReviewReasonsFromTheEndBeforeAnyRow()
    {
        // Arrange
        ReviewReason[] reasons =
            [.. Enumerable.Range(0, 400).Select(n => new ReviewReason.Finding(ReviewCategory.Tests, $"src/{n}.cs", new string('x', 300)))];

        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(transitions: 50), [ReviewRun(reasons), Run(["✗ Bash failed: boom"])], []);

        // Assert
        List<string> findings = [.. input.Facts.Select(f => f.Definition).Where(d => d.StartsWith("Review finding", StringComparison.Ordinal))];
        findings.Count.ShouldBeInRange(1, reasons.Length - 1);
        findings[0].ShouldContain("path src/0.cs:");
        findings[^1].ShouldContain($"path src/{findings.Count - 1}.cs:");
        input.Facts.Count(f => f.Definition.StartsWith("Transition", StringComparison.Ordinal)).ShouldBe(50);
        input.Facts.ShouldNotContain(f => f.Definition.StartsWith("Failed tool line", StringComparison.Ordinal));
    }

    [Fact]
    public void WhenTheRowsAloneExceed60KB_ShedsEveryReviewReasonThenTheOldestRows()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(transitions: 1000), [ReviewRun(new ReviewReason.MissingTests("None."))], []);

        // Assert
        Encoding.UTF8.GetByteCount(FactsSectionOf(input)).ShouldBeLessThanOrEqualTo(PostmortemInput.MaxBytes);
        input.Facts.ShouldNotContain(f => f.Definition.StartsWith("Missing tests", StringComparison.Ordinal));
        input.Facts[^1].Definition.ShouldStartWith("Clarification log");
    }
}
