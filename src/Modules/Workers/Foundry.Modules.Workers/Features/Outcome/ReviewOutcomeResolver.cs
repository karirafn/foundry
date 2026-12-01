using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Modules.Workers.Features.Verdicts;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>
/// Resolves a review run (ADR 0113) from its exit and its verdict alone: it has no branch, so the merge-request lookup
/// never runs. A failed exit, a classified parse failure, and a missing or invalid verdict fail the run as for triage.
/// A verdict that matches the schema is then checked against the facts the run was supplied at dispatch and the
/// principle ids its role can cite: code applies the fallback of every rule it breaks, and the run completes with the
/// outcome code derives from it.
/// </summary>
internal sealed class ReviewOutcomeResolver(
    IContainerOutputParser containerOutputParser,
    IWorkerRoleCatalogStore catalogStore) : IVerdictOutcomeResolver
{
    public const string NoSuppliedFactsDetail = "Review verdict cannot be checked: the run recorded no supplied review facts";

    public WorkerRole Role => WorkerRole.Review;

    public WorkerOutcome Resolve(IResolvableRun run, WorkerStatus? status, string? containerOutput)
    {
        RunResultSummary? summary = containerOutputParser.ParseRunResultSummary(containerOutput);

        if (!RunFailureClassifier.Succeeded(status, summary))
        {
            return new WorkerOutcome.Failure(
                RunFailureClassifier.Classify(containerOutputParser, status, containerOutput, summary, run),
                containerOutput,
                summary);
        }

        if (RunFailureClassifier.TryClassify(containerOutputParser.Parse(containerOutput), run) is { } classified)
        {
            return new WorkerOutcome.Failure(classified, containerOutput, summary);
        }

        if (containerOutputParser.ParseStructuredOutput(containerOutput) is not { } structuredOutput)
        {
            return new WorkerOutcome.Failure(
                new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.MissingDetail),
                containerOutput,
                summary);
        }

        if (ReviewVerdict.TryParse(structuredOutput) is not { } verdict)
        {
            return new WorkerOutcome.Failure(
                new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.InvalidDetail),
                containerOutput,
                summary);
        }

        if (run.SuppliedReviewFacts is not { } facts)
        {
            return new WorkerOutcome.Failure(
                new FailureReason.VerdictInvalid(NoSuppliedFactsDetail),
                containerOutput,
                summary,
                RunVerdict.Rejected(verdict.Friction));
        }

        ReviewVerdict.Valid valid = verdict.CheckAgainst(facts, PrincipleIdsOf(run.Role));

        return new WorkerOutcome.ReviewCompleted(valid, containerOutput, summary);
    }

    // Before the first image build after a start there is no catalog: no principle can be confirmed, so every cited
    // principle is dropped and a blocking finding that relied on one is demoted (ADR 0113). The adjustments keep the
    // verdict from approving without a person, rather than waiting on a build that may never complete.
    private HashSet<string> PrincipleIdsOf(WorkerRole role) =>
        catalogStore.Current is { } catalog
            ? new HashSet<string>(catalog.Content.Principles.IdsFor(role.PrincipleSections), StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
}
