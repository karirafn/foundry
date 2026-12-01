namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>The cause a postmortem names for a finished issue's friction.</summary>
internal enum DiagnosisCategory
{
    MissingTool,
    UnclearSpec,
    MissingContext,
    FlakyChecks,
    ReviewDisagreement,
    ModelLimit,
    Environment,
    FoundryDefect,
    Other,
}

internal static class DiagnosisCategoryTokens
{
    public static TokenTable<DiagnosisCategory> Table { get; } = new(
        ("missing_tool", DiagnosisCategory.MissingTool),
        ("unclear_spec", DiagnosisCategory.UnclearSpec),
        ("missing_context", DiagnosisCategory.MissingContext),
        ("flaky_checks", DiagnosisCategory.FlakyChecks),
        ("review_disagreement", DiagnosisCategory.ReviewDisagreement),
        ("model_limit", DiagnosisCategory.ModelLimit),
        ("environment", DiagnosisCategory.Environment),
        ("foundry_defect", DiagnosisCategory.FoundryDefect),
        ("other", DiagnosisCategory.Other));
}
