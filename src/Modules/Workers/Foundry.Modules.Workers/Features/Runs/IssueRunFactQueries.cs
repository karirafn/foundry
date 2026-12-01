using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;

using IssueRunFact = Foundry.Modules.Workers.Contracts.Queries.IssueRunFact;

namespace Foundry.Modules.Workers.Features.Runs;

internal sealed class IssueRunFactQueries(DbContext db) : IIssueRunFactQueries
{
    /// <summary>The prefix the Agent Transcript gives a failed tool call's line.</summary>
    internal const string FailedToolLinePrefix = "✗ ";

    public async Task<IReadOnlyList<IssueRunFact>> GetIssueRunFactsAsync(Guid issueId, CancellationToken cancellationToken)
    {
        IssueId id = IssueId.From(issueId);
        WorkerRole postmortem = WorkerRole.Postmortem;

        List<CompletedRun> completed = await db.Set<CompletedRun>()
            .AsNoTracking()
            .Where(run => run.IssueId == id && run.Role != postmortem)
            .ToListAsync(cancellationToken);
        List<FailedRun> failed = await db.Set<FailedRun>()
            .AsNoTracking()
            .Where(run => run.IssueId == id && run.Role != postmortem)
            .ToListAsync(cancellationToken);

        List<WorkerRunId> runIds = [.. completed.Select(run => run.Id).Concat(failed.Select(run => run.Id))];
        Dictionary<WorkerRunId, string> transcripts = await db.Set<WorkerRunTranscript>()
            .AsNoTracking()
            .Where(transcript => runIds.Contains(transcript.Id))
            .ToDictionaryAsync(transcript => transcript.Id, transcript => transcript.Transcript, cancellationToken);

        IEnumerable<IssueRunFact> completedFacts = completed.Select(run => Fact(
            run,
            IssueRunFact.CompletedOutcome,
            failureCategory: null,
            run.ResultSummary?.TotalCostUsd,
            run.CompletedAt,
            transcripts));
        IEnumerable<IssueRunFact> failedFacts = failed.Select(run => Fact(
            run,
            IssueRunFact.FailedOutcome,
            run.Reason.CategoryToken,
            run.ResultSummary?.TotalCostUsd,
            run.FailedAt,
            transcripts));

        return [.. completedFacts.Concat(failedFacts).OrderBy(fact => fact.EndedAt)];
    }

    private static IssueRunFact Fact(
        WorkerRun run,
        string outcome,
        string? failureCategory,
        decimal? costUsd,
        DateTimeOffset endedAt,
        Dictionary<WorkerRunId, string> transcripts) =>
        new(
            run.Id.Value,
            run.Role.Name,
            outcome,
            failureCategory,
            VerdictToken(run.VerdictStatus),
            [.. (run.Friction ?? []).Select(item => $"{FrictionCategoryTokens.ToToken(item.Category)}: {item.Note}")],
            run.ToolErrors is { } errors ? errors.FailedToolCalls.Values.Sum() + errors.MissingBinaries.Values.Sum() : null,
            costUsd,
            endedAt,
            transcripts.TryGetValue(run.Id, out string? transcript) ? FailedToolLines(transcript) : null);

    private static List<string> FailedToolLines(string transcript) =>
        [.. transcript.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith(FailedToolLinePrefix, StringComparison.Ordinal))];

    private static string? VerdictToken(RunVerdictStatus? status) => status switch
    {
        RunVerdictStatus.Done => "done",
        RunVerdictStatus.NeedsInput => "needs_input",
        RunVerdictStatus.Missing => "missing",
        RunVerdictStatus.Invalid => "invalid",
        _ => null,
    };
}
