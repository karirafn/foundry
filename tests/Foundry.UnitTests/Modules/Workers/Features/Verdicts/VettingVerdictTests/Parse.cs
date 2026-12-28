using System.Text.Json.Nodes;

using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.VettingVerdictTests;

public sealed class Parse
{
    private const string Reworked =
        """
        {"title": "Fetch before rebase", "summary": "s", "change": "c", "acceptanceCriteria": ["Given a, when b, then c"],
         "target": "repository", "evidence": ["e1"]}
        """;

    private readonly VettingVerdictParser _sut = new();

    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    private static string Verdict(string verdict, string? reworked = null, string reason = "Prepare already fetches origin.") =>
        reworked is null
            ? $$"""{"verdict": "{{verdict}}", "reason": "{{reason}}", "files": ["src/Prepare.cs"], "friction": []}"""
            : $$"""{"verdict": "{{verdict}}", "reason": "{{reason}}", "files": [], "friction": [], "reworked": {{reworked}}}""";

    [Fact]
    public void Role_IsVetting()
    {
        // Assert
        _sut.Role.ShouldBe(WorkerRole.Vetting);
    }

    [Fact]
    public void WhenTheSuggestionHolds_ReadsTheVerdictReasonAndFiles()
    {
        // Act
        VettingVerdict? verdict = VettingVerdict.TryParse(Json(Verdict("holds")));

        // Assert
        verdict.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => verdict.Verdict.ShouldBe(SuggestionVettingVerdicts.Holds),
            () => verdict.Reason.ShouldBe("Prepare already fetches origin."),
            () => verdict.Files.ShouldBe(["src/Prepare.cs"]),
            () => verdict.Reworked.ShouldBeNull());
        _sut.Parse(Json(Verdict("holds"))).Status.ShouldBe(RunVerdictStatus.Done);
    }

    [Fact]
    public void WhenTheSuggestionIsDismissed_ReadsADismissal()
    {
        // Act
        VettingVerdict? verdict = VettingVerdict.TryParse(Json(Verdict("dismiss")));

        // Assert
        verdict.ShouldNotBeNull().Verdict.ShouldBe(SuggestionVettingVerdicts.Dismiss);
    }

    [Fact]
    public void WhenTheSuggestionIsReworked_ReadsTheRewrittenSuggestion()
    {
        // Act
        VettingVerdict? verdict = VettingVerdict.TryParse(Json(Verdict("rework", Reworked)));

        // Assert
        verdict.ShouldNotBeNull().Verdict.ShouldBe(SuggestionVettingVerdicts.Rework);
        verdict.Reworked.ShouldBe(
            new SuggestionVettingRework("Fetch before rebase", "s", "c", ["Given a, when b, then c"], "repository", ["e1"]),
            new ReworkComparer());
    }

    [Fact]
    public void WhenAReworkCarriesNoRewrittenSuggestion_TheVerdictIsInvalid()
    {
        // Act
        RunVerdict verdict = _sut.Parse(Json(Verdict("rework")));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Theory]
    [InlineData("holds")]
    [InlineData("dismiss")]
    public void WhenAVerdictOtherThanReworkCarriesARewrittenSuggestion_TheVerdictIsInvalid(string verdict)
    {
        // Act
        RunVerdict parsed = _sut.Parse(Json(Verdict(verdict, Reworked)));

        // Assert
        parsed.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheVerdictIsUnknown_TheVerdictIsInvalid()
    {
        // Act
        RunVerdict verdict = _sut.Parse(Json(Verdict("premise_false")));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheReasonExceeds300Characters_TheVerdictIsInvalid()
    {
        // Act
        RunVerdict verdict = _sut.Parse(Json(Verdict("holds", reason: new string('r', 301))));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheReasonIs300Characters_TheVerdictIsDone()
    {
        // Act
        RunVerdict verdict = _sut.Parse(Json(Verdict("holds", reason: new string('r', 300))));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Done);
    }

    [Fact]
    public void WhenTheReworkTargetIsARepositoryId_TheVerdictIsInvalid()
    {
        // Arrange
        string reworked = Reworked.Replace("\"repository\"", "\"6d1f0a4e-9a51-4c0f-9a3c-111111111111\"", StringComparison.Ordinal);

        // Act
        RunVerdict verdict = _sut.Parse(Json(Verdict("rework", reworked)));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheReworkHasNoAcceptanceCriteria_TheVerdictIsInvalid()
    {
        // Arrange
        string reworked = Reworked.Replace("[\"Given a, when b, then c\"]", "[]", StringComparison.Ordinal);

        // Act
        RunVerdict verdict = _sut.Parse(Json(Verdict("rework", reworked)));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheVerdictOmitsFriction_TheVerdictIsInvalid()
    {
        // Act
        RunVerdict verdict = _sut.Parse(Json("""{"verdict": "holds", "reason": "r", "files": []}"""));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    private sealed class ReworkComparer : IEqualityComparer<SuggestionVettingRework?>
    {
        public bool Equals(SuggestionVettingRework? x, SuggestionVettingRework? y) =>
            x is not null && y is not null
            && x.Title == y.Title && x.Summary == y.Summary && x.Change == y.Change && x.Target == y.Target
            && x.AcceptanceCriteria.SequenceEqual(y.AcceptanceCriteria) && x.Evidence.SequenceEqual(y.Evidence);

        public int GetHashCode(SuggestionVettingRework? obj) => 0;
    }
}
