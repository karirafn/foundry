using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts;

/// <param name="BranchName">The branch the run works on, or <see langword="null"/> for a run that gets none (triage).</param>
/// <param name="Clarifications">
/// The issue's clarification log (ADR 0096), rendered into the run's prompt. Optional only so claims enqueued before
/// the log existed still deserialize; <see langword="null"/> reads as an empty log.
/// </param>
/// <param name="Demand">
/// The issue's Implement Demand for an implement run. Optional so claims enqueued before it existed still deserialize;
/// Workers reads <see langword="null"/> as <see cref="ImplementDemand.Demanding"/>.
/// </param>
/// <param name="Screenshots">
/// Whether an implement run owes pull request screenshots, from the issue's latest ready triage verdict. Optional so claims
/// enqueued before it existed still deserialize; <see langword="null"/> reads as <see cref="ScreenshotRequirement.None"/>.
/// </param>
/// <param name="DescriptionItems">
/// What an implement run's pull request description must record, from the issue's latest ready triage verdict, in
/// triage's order. Optional so claims enqueued before it existed still deserialize; <see langword="null"/> reads as none.
/// </param>
/// <param name="GateRevertedPaths">
/// The files the Diff gate reverted in the issue's runs since the last person-started round, which a revision run is
/// told never to commit again. Optional so claims enqueued before it existed still deserialize; <see langword="null"/>
/// reads as none.
/// </param>
public sealed record ClaimedIssueDispatch(
    IssueId IssueId,
    WorkerRunId WorkerRunId,
    int IssueNumber,
    string Title,
    string RepositorySlug,
    Uri CloneUrl,
    BranchName? BranchName,
    MonitoredRepositoryId MonitoredRepositoryId,
    WorkerProvider Provider,
    DispatchContext Context,
    string IssueApiUrl,
    IReadOnlyList<Clarification>? Clarifications = null,
    ImplementDemand? Demand = null,
    ScreenshotRequirement? Screenshots = null,
    IReadOnlyList<string>? GateRevertedPaths = null,
    IReadOnlyList<string>? DescriptionItems = null);
