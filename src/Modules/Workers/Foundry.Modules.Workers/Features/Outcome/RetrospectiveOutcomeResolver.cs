using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Verdicts;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>
/// Resolves a retrospective run from its exit and its verdict alone, as for triage: only a run that exited 0 with a
/// schema-valid verdict completes, and a missing or invalid verdict fails it as <c>verdict_invalid</c>.
/// </summary>
internal sealed class RetrospectiveOutcomeResolver(IContainerOutputParser containerOutputParser) : IVerdictOutcomeResolver
{
    public WorkerRole Role => WorkerRole.Retrospective;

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

        return RetrospectiveVerdict.TryParse(structuredOutput) is { } verdict
            ? new WorkerOutcome.RetrospectiveCompleted(verdict, containerOutput, summary)
            : new WorkerOutcome.Failure(
                new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.InvalidDetail),
                containerOutput,
                summary);
    }
}
