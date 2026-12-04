using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.PostmortemVerdictTests;

public sealed class Parse
{
    private const string Diagnosis =
        """{"category": "unclear_spec", "summary": "The issue named the wrong file.", "evidence": ["i1", "i3"]}""";

    private const string Suggestion =
        """
        {"target": "repository", "title": "Name files", "summary": "s", "change": "c",
         "acceptanceCriteria": ["Given a, when b, then c"], "type": "documentation", "benefit": 4,
         "effort": "S", "confidence": "medium", "evidence": ["i1"]}
        """;

    private readonly PostmortemVerdictParser _sut = new();

    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Role_IsPostmortem()
    {
        // Assert
        _sut.Role.ShouldBe(WorkerRole.Postmortem);
    }

    [Fact]
    public void WhenTheVerdictHasNoSuggestion_ReadsTheDiagnosis()
    {
        // Act
        PostmortemVerdict? verdict = PostmortemVerdict.TryParse(Json($$"""{"diagnosis": {{Diagnosis}}, "friction": []}"""));

        // Assert
        verdict.ShouldNotBeNull();
        verdict.Diagnosis.Category.ShouldBe("unclear_spec");
        verdict.Diagnosis.Evidence.ShouldBe(["i1", "i3"]);
        verdict.Suggestion.ShouldBeNull();
    }

    [Fact]
    public void WhenTheVerdictHasASuggestion_ReadsIt()
    {
        // Act
        PostmortemVerdict? verdict = PostmortemVerdict.TryParse(
            Json($$"""{"diagnosis": {{Diagnosis}}, "friction": [], "suggestion": {{Suggestion}}}"""));

        // Assert
        verdict.ShouldNotBeNull();
        verdict.Suggestion.ShouldNotBeNull();
        verdict.Suggestion.TargetsRepository.ShouldBeTrue();
        verdict.Suggestion.Benefit.ShouldBe(4);
    }

    [Theory]
    [InlineData("""{"diagnosis": {"category": "bad", "summary": "s", "evidence": ["i1"]}, "friction": []}""")]
    [InlineData("""{"diagnosis": {"category": "other", "summary": "s", "evidence": []}, "friction": []}""")]
    [InlineData("""{"diagnosis": {"category": "other", "summary": "s", "evidence": ["x1"]}, "friction": []}""")]
    [InlineData("""{"diagnosis": {"category": "other", "summary": "", "evidence": ["i1"]}, "friction": []}""")]
    [InlineData("""{"diagnosis": {"category": "other", "summary": "s", "evidence": ["i1"]}}""")]
    [InlineData("""{"friction": []}""")]
    [InlineData("""{"diagnosis": {"category": "other", "summary": "s", "evidence": ["i1"]}, "friction": [], "extra": 1}""")]
    public void WhenTheVerdictBreaksTheSchema_RecordsAnInvalidVerdict(string json)
    {
        // Act
        RunVerdict verdict = _sut.Parse(Json(json));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheSummaryExceeds300Characters_RecordsAnInvalidVerdict()
    {
        // Arrange
        string summary = new('a', 301);

        // Act
        RunVerdict verdict = _sut.Parse(
            Json($$"""{"diagnosis": {"category": "other", "summary": "{{summary}}", "evidence": ["i1"]}, "friction": []}"""));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheSuggestionLacksEvidence_RecordsAnInvalidVerdict()
    {
        // Arrange
        string suggestion = Suggestion.Replace("\"evidence\": [\"i1\"]", "\"evidence\": []", StringComparison.Ordinal);

        // Act
        RunVerdict verdict = _sut.Parse(Json($$"""{"diagnosis": {{Diagnosis}}, "friction": [], "suggestion": {{suggestion}}}"""));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheVerdictIsValid_RecordsADoneVerdict()
    {
        // Act
        RunVerdict verdict = _sut.Parse(Json($$"""{"diagnosis": {{Diagnosis}}, "friction": []}"""));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Done);
    }

    [Fact]
    public void WhenTheVerdictHasASighting_ReadsIt()
    {
        // Act
        PostmortemVerdict? verdict = PostmortemVerdict.TryParse(Json($$$"""
            {"diagnosis": {{{Diagnosis}}}, "friction": [],
             "sighting": {"suggestionId": "s2", "evidence": ["i1", "i3"], "reRaiseReason": "The tool is still missing."}}
            """));

        // Assert
        verdict.ShouldNotBeNull();
        verdict.Sighting.ShouldNotBeNull();
        verdict.Sighting.ShouldSatisfyAllConditions(
            () => verdict.Sighting.SuggestionId.ShouldBe("s2"),
            () => verdict.Sighting.Evidence.ShouldBe(["i1", "i3"]),
            () => verdict.Sighting.ReRaiseReason.ShouldBe("The tool is still missing."));
    }

    [Fact]
    public void WhenTheSightingHasNoReRaiseReason_ReadsItWithout()
    {
        // Act
        PostmortemVerdict? verdict = PostmortemVerdict.TryParse(Json($$$"""
            {"diagnosis": {{{Diagnosis}}}, "friction": [], "sighting": {"suggestionId": "s1", "evidence": ["i1"]}}
            """));

        // Assert
        verdict.ShouldNotBeNull();
        verdict.Sighting.ShouldNotBeNull();
        verdict.Sighting.ReRaiseReason.ShouldBeNull();
    }

    [Fact]
    public void WhenTheVerdictHasASuggestionAndASighting_ReadsBoth()
    {
        // Act
        PostmortemVerdict? verdict = PostmortemVerdict.TryParse(Json($$$"""
            {"diagnosis": {{{Diagnosis}}}, "friction": [], "suggestion": {{{Suggestion}}},
             "sighting": {"suggestionId": "s1", "evidence": ["i1"]}}
            """));

        // Assert
        verdict.ShouldNotBeNull();
        verdict.ShouldSatisfyAllConditions(
            () => verdict.Suggestion.ShouldNotBeNull(),
            () => verdict.Sighting.ShouldNotBeNull());
    }

    [Theory]
    [InlineData("""{"suggestionId": "x1", "evidence": ["i1"]}""")]
    [InlineData("""{"suggestionId": "s", "evidence": ["i1"]}""")]
    [InlineData("""{"suggestionId": "s1", "evidence": []}""")]
    [InlineData("""{"suggestionId": "s1", "evidence": ["s1"]}""")]
    [InlineData("""{"suggestionId": "s1"}""")]
    [InlineData("""{"evidence": ["i1"]}""")]
    [InlineData("""{"suggestionId": "s1", "evidence": ["i1"], "reRaiseReason": ""}""")]
    [InlineData("""{"suggestionId": "s1", "evidence": ["i1"], "extra": 1}""")]
    [InlineData("\"s1\"")]
    public void WhenTheSightingBreaksTheSchema_RecordsAnInvalidVerdict(string sighting)
    {
        // Act
        RunVerdict verdict = _sut.Parse(Json($$$"""{"diagnosis": {{{Diagnosis}}}, "friction": [], "sighting": {{{sighting}}}}"""));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenTheReRaiseReasonExceeds300Characters_RecordsAnInvalidVerdict()
    {
        // Arrange
        string reason = new('r', 301);

        // Act
        RunVerdict verdict = _sut.Parse(Json($$$"""
            {"diagnosis": {{{Diagnosis}}}, "friction": [], "sighting": {"suggestionId": "s1", "evidence": ["i1"], "reRaiseReason": "{{{reason}}}"}}
            """));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }
}
