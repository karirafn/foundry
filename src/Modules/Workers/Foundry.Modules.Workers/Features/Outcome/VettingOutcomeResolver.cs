using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Verdicts;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>
/// Resolves a vetting run from its exit and its verdict alone, as for the retrospective: only a run that exited 0 with a
/// schema-valid verdict completes. A missing or invalid verdict, or a rework citing an evidence id the run was not
/// supplied, fails it as <c>verdict_invalid</c>.
/// </summary>
internal sealed class VettingOutcomeResolver(IContainerOutputParser containerOutputParser) : IVerdictOutcomeResolver
{
    public WorkerRole Role => WorkerRole.Vetting;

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

        if (VettingVerdict.TryParse(structuredOutput) is not { } verdict)
        {
            return new WorkerOutcome.Failure(
                new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.InvalidDetail),
                containerOutput,
                summary);
        }

        IReadOnlyList<string> supplied = run.SuppliedEvidenceIds ?? [];

        return verdict.Reworked is { } reworked && reworked.Evidence.Any(id => !supplied.Contains(id, StringComparer.Ordinal))
            ? new WorkerOutcome.Failure(
                new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.InvalidDetail),
                containerOutput,
                summary,
                RunVerdict.Rejected(verdict.Friction))
            : new WorkerOutcome.VettingCompleted(verdict, containerOutput, summary);
    }
}
