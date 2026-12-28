using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Features;

internal static class TriageDetailsMapping
{
    internal static IssueKindDetails BuildKindDetails(Issue issue) =>
        issue.KindClassification switch
        {
            KindClassification.Labelled labelled => new IssueKindDetails(
                IssueKindDetails.LabelledSource,
                labelled.Kind.Value,
                issue.ConflictingTriageKind?.Value),
            KindClassification.Triaged triaged => new IssueKindDetails(IssueKindDetails.TriagedSource, triaged.Kind.Value, null),
            _ => new IssueKindDetails(IssueKindDetails.UnclassifiedSource, null, null),
        };

    internal static TriageVerdictDetails? BuildTriageDetails(Issue issue) =>
        issue.TriageVerdict switch
        {
            TriageVerdict.Ready ready => new TriageVerdictDetails(
                TriageVerdictDetails.ReadyOutcome,
                ready.Kind.Value,
                [],
                ready.DecidedAt,
                ready.Screenshots switch
                {
                    ScreenshotRequirement.Required => TriageVerdictDetails.RequiredScreenshots,
                    ScreenshotRequirement.None => TriageVerdictDetails.NoScreenshots,
                    _ => throw new System.Diagnostics.UnreachableException($"Unknown ScreenshotRequirement: {ready.Screenshots}"),
                },
                ready.ScreenshotsReason),
            TriageVerdict.NeedsInput needsInput => new TriageVerdictDetails(
                TriageVerdictDetails.NeedsInputOutcome,
                needsInput.Kind.Value,
                [.. needsInput.Questions.Select(q => q.Question)],
                needsInput.DecidedAt),
            TriageVerdict.Blocked blocked => new TriageVerdictDetails(
                TriageVerdictDetails.BlockedOutcome,
                blocked.Kind.Value,
                [],
                blocked.DecidedAt),
            _ => null,
        };
}
