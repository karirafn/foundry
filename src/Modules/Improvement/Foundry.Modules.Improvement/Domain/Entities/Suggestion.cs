using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Domain.Vetting;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Entities;

/// <summary>
/// A proposed improvement to Foundry or one monitored repository, raised by an improvement role's verdict and backed by
/// cited metric entries. Code ranks it; the operator decides whether it becomes an issue.
/// </summary>
internal sealed class Suggestion : AggregateRoot<SuggestionId>
{
    private const string IssueClosedReason = "issue closed";

    /// <summary>The most reworks vetting may make; a rework past them dismisses the suggestion.</summary>
    public const int MaxVettingReworks = 2;

    /// <summary>How many failed vetting runs in a row are retried before the suggestion waits for the operator's retry.</summary>
    public const int VettingAttemptBudget = 3;

    // The outbox dead-letters a request within about a minute of failed deliveries; past this age a pending request can
    // only be a dead letter, so a new one is accepted. The marker search keeps a late delivery from filing a second issue.
    private static readonly TimeSpan PendingRequestExpiry = TimeSpan.FromMinutes(15);

    private readonly List<Sighting> _sightings = [];
    private readonly List<SuggestionStateChange> _stateHistory = [];
    private readonly List<MeasuredEntry> _measuredEntries = [];
    private readonly List<SuggestionVersion> _versions = [];

    // Private parameterless constructor for EF Core materialization.
    private Suggestion() : base(default)
    {
    }

    private Suggestion(SuggestionId id, SuggestionDraft draft, DateTimeOffset raisedAt) : base(id)
    {
        TargetRepositoryId = draft.Target.RepositoryId;
        Title = draft.Title;
        Summary = draft.Summary;
        Change = draft.Change;
        AcceptanceCriteria = draft.AcceptanceCriteria;
        Type = draft.Type;
        Benefit = draft.Benefit;
        Effort = draft.Effort;
        Confidence = draft.Confidence;
        Files = draft.Files;
        RevertOf = draft.RevertOf;
        State = SuggestionState.Vetting;
        StateChangedAt = raisedAt;
        CreatedAt = raisedAt;
    }

    public MonitoredRepositoryId? TargetRepositoryId { get; private set; }

    public SuggestionTarget Target => SuggestionTarget.From(TargetRepositoryId);

    public SuggestionText Title { get; private set; } = null!;

    public SuggestionText Summary { get; private set; } = null!;

    public SuggestionText Change { get; private set; } = null!;

    public IReadOnlyList<SuggestionText> AcceptanceCriteria { get; private set; } = [];

    public SuggestionType Type { get; private set; }

    public Benefit Benefit { get; private set; }

    public Effort Effort { get; private set; }

    public Confidence Confidence { get; private set; }

    /// <summary>The repository paths the change touches; empty when the role named none.</summary>
    public IReadOnlyList<string> Files { get; private set; } = [];

    /// <summary>The merged or measured suggestion this one proposes to undo; <see langword="null"/> for any other suggestion.</summary>
    public SuggestionId? RevertOf { get; private set; }

    public SuggestionState State { get; private set; }

    /// <summary>When the suggestion entered its current state: the time a dismissal or withdrawal is measured from.</summary>
    public DateTimeOffset StateChangedAt { get; private set; }

    /// <summary>Whether a citation ever reopened it after a dismissal, withdrawal or going stale.</summary>
    public bool ReRaised { get; private set; }

    /// <summary>How many accepted <c>retrospective</c> verdicts in a row have not cited it while open.</summary>
    public int UncitedRetrospectiveVerdicts { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The number of the issue filed from this suggestion; <see langword="null"/> until one is filed.</summary>
    public int? FiledIssueNumber { get; private set; }

    public string? FiledIssueUrl { get; private set; }

    /// <summary>Where the operator's latest request to file an issue stands; <see langword="null"/> before any request.</summary>
    public FilingStatus? FilingStatus { get; private set; }

    /// <summary>Why the provider refused the latest filing request; set only while <see cref="FilingStatus"/> is failed.</summary>
    public string? FilingFailureReason { get; private set; }

    public DateTimeOffset? FilingRequestedAt { get; private set; }

    /// <summary>
    /// The repository the latest filing request files to: the target repository, or the Foundry repository for a Foundry
    /// target, which the setting may later point elsewhere. A filed issue is looked up by it and its number.
    /// </summary>
    public MonitoredRepositoryId? FilingRepositoryId { get; private set; }

    /// <summary>When the filed issue completed with its pull request merged; <see langword="null"/> before that.</summary>
    public DateTimeOffset? MergedAt { get; private set; }

    /// <summary>The pull request the filed issue completed with; <see langword="null"/> before the merge or when none was linked.</summary>
    public string? MergedPullRequestUrl { get; private set; }

    /// <summary>
    /// The commit the merge landed as; read for a Foundry target only, whose after-window starts at the first run whose
    /// Foundry build contains it. <see langword="null"/> until the provider named it.
    /// </summary>
    public CommitSha? MergeCommit { get; private set; }

    /// <summary>When the change took effect and the after-window started; <see langword="null"/> until then.</summary>
    public DateTimeOffset? AfterWindowStart { get; private set; }

    /// <summary>When the after-window ended; set once measured, <see langword="null"/> when no window ever started.</summary>
    public DateTimeOffset? AfterWindowEnd { get; private set; }

    /// <summary>Whether the change helped; set once measured.</summary>
    public MeasurementOutcome? Outcome { get; private set; }

    /// <summary>Each cited entry compared over the before-window and the after-window; set once measured.</summary>
    public IReadOnlyList<MeasuredEntry> MeasuredEntries => _measuredEntries;

    /// <summary>The distinct entries every sighting cited, each with the definition its latest citation recorded.</summary>
    public IReadOnlyList<EvidenceSnapshot> CitedEntries =>
    [
        .. _sightings
            .OrderByDescending(s => s.RecordedAt)
            .SelectMany(s => s.Evidence)
            .DistinctBy(e => e.EntryId)
            .OrderBy(e => e.EntryId, StringComparer.Ordinal),
    ];

    public IReadOnlyList<Sighting> Sightings => _sightings;

    public IReadOnlyList<SuggestionStateChange> StateHistory => _stateHistory;

    public int SightingCount => _sightings.Count(s => s.Counted);

    /// <summary>Every text the suggestion has had, the intake text first; the suggestion's own text mirrors the latest.</summary>
    public IReadOnlyList<SuggestionVersion> Versions => _versions;

    /// <summary>The round of the latest version: how many reworks vetting has made.</summary>
    public int Round => _versions.Count == 0 ? 0 : _versions.Max(v => v.Round);

    /// <summary>Whether a vetting run ever upheld it: the only way out of vetting into open.</summary>
    public bool UpheldByVetting =>
        _stateHistory.Exists(c => c.From == SuggestionState.Vetting && c.To == SuggestionState.Open);

    /// <summary>The vetting request whose result is acted on; <see langword="null"/> when none is awaited.</summary>
    public Guid? CurrentVettingId { get; private set; }

    /// <summary>How many vetting runs failed, not counting holds, since the budget was last reset.</summary>
    public int VettingAttempts { get; private set; }

    /// <summary>The last failure's category and reason; set only while the vetting attempt budget is spent.</summary>
    public string? VettingFailureReason { get; private set; }

    /// <summary>Raises a suggestion into vetting and raises <see cref="SuggestionVettingRequested"/> for its intake text.</summary>
    /// <exception cref="ArgumentException"><paramref name="evidence"/> is empty: a suggestion needs at least one cited entry.</exception>
    public static Suggestion Raise(
        SuggestionDraft draft,
        ImprovementRole role,
        Guid workerRunId,
        IReadOnlyList<EvidenceSnapshot> evidence,
        DateTimeOffset raisedAt)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(evidence);

        if (evidence.Count == 0)
        {
            throw new ArgumentException("A suggestion needs at least one cited metric entry.", nameof(evidence));
        }

        Suggestion suggestion = new(SuggestionId.New(), draft, raisedAt);
        suggestion._versions.Add(SuggestionVersion.Intake(
            draft.Title,
            draft.Summary,
            draft.Change,
            draft.AcceptanceCriteria,
            draft.Target.RepositoryId,
            raisedAt));
        suggestion._sightings.Add(Sighting.Record(role, workerRunId, evidence, counted: true, reRaiseReason: null, raisedAt));
        suggestion._stateHistory.Add(SuggestionStateChange.Record(
            from: null,
            SuggestionState.Vetting,
            raisedAt,
            $"raised by {ImprovementRoleTokens.Table.ToToken(role)}",
            workerRunId));
        suggestion.RequestVetting();
        return suggestion;
    }

    /// <summary>
    /// Records a verdict's citation of this suggestion. A suggestion in vetting, or an open, filed, merged or measured one,
    /// records it as a sighting, counted when it brings a run id no earlier sighting cited. A dismissed, closed-unmerged,
    /// withdrawn or stale suggestion reopens into vetting, raising <see cref="SuggestionVettingRequested"/>, only when every
    /// new run ended after it entered that state and <paramref name="reRaiseReason"/> says why its reason no longer holds;
    /// a run with no end time in <paramref name="runEndTimes"/> has not ended.
    /// </summary>
    public CitationOutcome Cite(
        ImprovementRole role,
        Guid workerRunId,
        IReadOnlyList<EvidenceSnapshot> evidence,
        string? reRaiseReason,
        IReadOnlyDictionary<Guid, DateTimeOffset> runEndTimes,
        DateTimeOffset citedAt)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(runEndTimes);

        List<Guid> newRunIds = NewRunIds(evidence);

        if (!IsClosed)
        {
            bool counted = newRunIds.Count > 0;
            _sightings.Add(Sighting.Record(role, workerRunId, evidence, counted, reRaiseReason: null, citedAt));
            UncitedRetrospectiveVerdicts = 0;
            return counted ? CitationOutcome.Counted : CitationOutcome.Recorded;
        }

        bool everyNewRunEndedAfterClosing = newRunIds.Count > 0
            && newRunIds.TrueForAll(runId => runEndTimes.TryGetValue(runId, out DateTimeOffset endedAt) && endedAt > StateChangedAt);

        if (!everyNewRunEndedAfterClosing)
        {
            return CitationOutcome.EvidenceNotNewer;
        }

        if (string.IsNullOrWhiteSpace(reRaiseReason))
        {
            return CitationOutcome.ReRaiseReasonMissing;
        }

        string reason = reRaiseReason.Trim();
        _sightings.Add(Sighting.Record(role, workerRunId, evidence, counted: true, reason, citedAt));
        MoveTo(SuggestionState.Vetting, citedAt, $"re-raised: {reason}", workerRunId);
        RequestVetting();
        ReRaised = true;
        UncitedRetrospectiveVerdicts = 0;
        return CitationOutcome.Reopened;
    }

    /// <summary>
    /// Withdraws an open suggestion; returns <see langword="false"/> and changes nothing in any other state or while a
    /// filing request is pending, since the issue it files would then have no suggestion tracking it.
    /// </summary>
    public bool Withdraw(Withdrawal withdrawal, DateTimeOffset withdrawnAt, Guid workerRunId)
    {
        ArgumentNullException.ThrowIfNull(withdrawal);

        if (IsFilingPending(withdrawnAt))
        {
            return false;
        }

        return TryMove(SuggestionState.Open, SuggestionState.Withdrawn, withdrawnAt, withdrawal.Reason, workerRunId);
    }

    /// <summary>
    /// Counts one accepted <c>retrospective</c> verdict that did not cite this open suggestion, and moves it to stale when
    /// <see cref="ImprovementThresholds.RetrospectivesUntilStale"/> such verdicts came in a row. Returns whether it went stale.
    /// Counts nothing while a filing request is pending.
    /// </summary>
    public bool CountUncitedRetrospective(DateTimeOffset verdictAt, Guid workerRunId)
    {
        if (State != SuggestionState.Open || IsFilingPending(verdictAt))
        {
            return false;
        }

        UncitedRetrospectiveVerdicts++;

        if (UncitedRetrospectiveVerdicts < ImprovementThresholds.RetrospectivesUntilStale)
        {
            return false;
        }

        MoveTo(
            SuggestionState.Stale,
            verdictAt,
            $"not cited by {ImprovementThresholds.RetrospectivesUntilStale} retrospective verdicts in a row",
            workerRunId);
        return true;
    }

    /// <summary>The operator dismisses an open suggestion, or one in vetting, whose pending verdict is then ignored.</summary>
    public bool Dismiss(SuggestionText reason, DateTimeOffset dismissedAt)
    {
        ArgumentNullException.ThrowIfNull(reason);

        if (State is not (SuggestionState.Open or SuggestionState.Vetting))
        {
            return false;
        }

        EndVetting();
        MoveTo(SuggestionState.Dismissed, dismissedAt, reason.Value, workerRunId: null);
        return true;
    }

    /// <summary>
    /// Moves an open suggestion into vetting and raises <see cref="SuggestionVettingRequested"/>. Returns
    /// <see langword="false"/> and changes nothing in any other state or while a filing request is pending, since the
    /// issue it files would then belong to a suggestion that is not open.
    /// </summary>
    public bool EnterVetting(DateTimeOffset at, string reason, Guid? workerRunId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        if (State != SuggestionState.Open || IsFilingPending(at))
        {
            return false;
        }

        MoveTo(SuggestionState.Vetting, at, reason, workerRunId);
        RequestVetting();
        return true;
    }

    /// <summary>
    /// Acts on the verdict of the vetting run <paramref name="workerRunId"/> for request <paramref name="vettingId"/>.
    /// <c>holds</c> opens the suggestion; <c>rework</c> stores the next version and requests a fresh vetting, unless
    /// <see cref="MaxVettingReworks"/> reworks were already made, which dismisses it; <c>dismiss</c> dismisses it.
    /// Returns <see langword="false"/> and changes nothing unless the suggestion is in vetting awaiting that request.
    /// </summary>
    public bool ApplyVettingVerdict(Guid vettingId, Guid workerRunId, VettingVerdict verdict, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(verdict);

        if (!AwaitsVetting(vettingId))
        {
            return false;
        }

        switch (verdict)
        {
            case VettingVerdict.Holds:
                EndVetting();
                MoveTo(SuggestionState.Open, at, $"upheld by vetting: {verdict.Reason}", workerRunId);
                break;
            case VettingVerdict.Reworked when Round >= MaxVettingReworks:
                EndVetting();
                MoveTo(
                    SuggestionState.Dismissed,
                    at,
                    $"dismissed by vetting after {MaxVettingReworks} reworks: {verdict.Reason}",
                    workerRunId);
                break;
            case VettingVerdict.Reworked reworked:
                Rework(reworked, workerRunId, at);
                break;
            case VettingVerdict.Dismissed:
                EndVetting();
                MoveTo(SuggestionState.Dismissed, at, verdict.Reason, workerRunId);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "Unknown vetting verdict.");
        }

        return true;
    }

    /// <summary>
    /// Records that the vetting run for request <paramref name="vettingId"/> failed. A hold spends no attempt and is
    /// requested again; any other failure spends one, and is requested again until <see cref="VettingAttemptBudget"/> are
    /// spent, when the suggestion stays in vetting with <see cref="VettingFailureReason"/> set until the operator retries.
    /// Returns <see langword="false"/> and changes nothing unless the suggestion is in vetting awaiting that request.
    /// </summary>
    public bool RecordVettingFailed(Guid vettingId, string category, string reason, bool isHold)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        if (!AwaitsVetting(vettingId))
        {
            return false;
        }

        if (isHold)
        {
            RequestVetting();
            return true;
        }

        VettingAttempts++;

        if (VettingAttempts < VettingAttemptBudget)
        {
            RequestVetting();
            return true;
        }

        CurrentVettingId = null;
        VettingFailureReason = $"{category}: {reason}";
        return true;
    }

    /// <summary>
    /// The operator retries vetting: resets the attempt budget, keeps the round and raises a fresh request, so a late
    /// result of the earlier one is ignored. Returns <see langword="false"/> and changes nothing outside vetting.
    /// </summary>
    public bool RetryVetting()
    {
        if (State != SuggestionState.Vetting)
        {
            return false;
        }

        VettingAttempts = 0;
        VettingFailureReason = null;
        RequestVetting();
        return true;
    }

    /// <summary>
    /// Records the operator's request to file this open suggestion as an issue on <paramref name="repositoryId"/> with
    /// <paramref name="text"/>, and raises <see cref="SuggestionIssueRequested"/> with the trigger label and the type label.
    /// Fails while the suggestion is not open or an earlier request is pending and younger than its expiry.
    /// </summary>
    public Result RequestIssue(IssueText text, MonitoredRepositoryId repositoryId, DateTimeOffset requestedAt)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (State != SuggestionState.Open)
        {
            return SuggestionFilingErrors.NotOpen(SuggestionStateTokens.Table.ToToken(State));
        }

        if (IsFilingPending(requestedAt))
        {
            return SuggestionFilingErrors.RequestPending;
        }

        FilingStatus = ValueObjects.FilingStatus.Requested;
        FilingRequestedAt = requestedAt;
        FilingRepositoryId = repositoryId;
        FilingFailureReason = null;
        AddIntegrationEvent(new SuggestionIssueRequested(
            Id.Value,
            repositoryId.Value,
            text.Title,
            text.Body,
            [SuggestionIssueRequested.TriggerLabel, SuggestionTypeTokens.Table.ToToken(Type)]));
        return Result.Ok();
    }

    /// <summary>
    /// Records the filed issue and moves an open suggestion to issue created; returns <see langword="false"/> and changes
    /// nothing in any other state. An issue the provider filed without the trigger label still counts as created.
    /// </summary>
    public bool MarkIssueCreated(int issueNumber, string issueUrl, bool triggerLabelApplied, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(issueUrl);

        if (!TryMove(SuggestionState.Open, SuggestionState.IssueCreated, createdAt, "issue created"))
        {
            return false;
        }

        FiledIssueNumber = issueNumber;
        FiledIssueUrl = issueUrl;
        FilingStatus = triggerLabelApplied ? ValueObjects.FilingStatus.Filed : ValueObjects.FilingStatus.FiledWithoutTriggerLabel;
        FilingFailureReason = null;
        return true;
    }

    /// <summary>
    /// Records why the provider refused the pending filing request and clears it, so the operator may request again.
    /// Returns <see langword="false"/> and changes nothing when no request is pending.
    /// </summary>
    public bool RecordFilingFailed(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        if (FilingStatus != ValueObjects.FilingStatus.Requested)
        {
            return false;
        }

        FilingStatus = ValueObjects.FilingStatus.Failed;
        FilingFailureReason = reason;
        return true;
    }

    public bool CloseUnmerged(DateTimeOffset closedAt) =>
        TryMove(SuggestionState.IssueCreated, SuggestionState.ClosedUnmerged, closedAt, IssueClosedReason);

    /// <summary>
    /// Moves a suggestion whose filed issue completed with its pull request merged to merged. A change to another
    /// repository takes effect when it merges, so its after-window starts then; a change to Foundry takes effect only once
    /// a run is claimed by a build that contains it (<see cref="StartAfterWindow"/>). Returns <see langword="false"/> and
    /// changes nothing in any state but issue created.
    /// </summary>
    public bool MarkMerged(DateTimeOffset mergedAt, string? pullRequestUrl)
    {
        if (!TryMove(SuggestionState.IssueCreated, SuggestionState.Merged, mergedAt, "merged"))
        {
            return false;
        }

        MergedAt = mergedAt;
        MergedPullRequestUrl = pullRequestUrl;

        if (!Target.IsFoundry)
        {
            AfterWindowStart = mergedAt;
        }

        return true;
    }

    /// <summary>Records the commit a Foundry-targeted merge landed as; returns whether it was recorded.</summary>
    public bool RecordMergeCommit(CommitSha mergeCommit)
    {
        if (State != SuggestionState.Merged || !Target.IsFoundry || MergeCommit is not null)
        {
            return false;
        }

        MergeCommit = mergeCommit;
        return true;
    }

    /// <summary>
    /// Starts a merged suggestion's after-window at <paramref name="start"/>, the creation of the first run whose build
    /// contains the change. Returns <see langword="false"/> and changes nothing when it already started, the suggestion
    /// is not merged, or <paramref name="start"/> is before the merge.
    /// </summary>
    public bool StartAfterWindow(DateTimeOffset start)
    {
        if (State != SuggestionState.Merged || AfterWindowStart is not null || start < MergedAt)
        {
            return false;
        }

        AfterWindowStart = start;
        return true;
    }

    /// <summary>Records the before-and-after comparison and moves a merged suggestion to measured.</summary>
    public bool MarkMeasured(Measurement measurement, DateTimeOffset measuredAt)
    {
        ArgumentNullException.ThrowIfNull(measurement);

        MeasurementOutcome outcome = measurement.Outcome;

        if (!TryMove(
            SuggestionState.Merged,
            SuggestionState.Measured,
            measuredAt,
            $"measured: {MeasurementOutcomeTokens.Display(outcome)}"))
        {
            return false;
        }

        AfterWindowStart = measurement.AfterFrom ?? AfterWindowStart;
        AfterWindowEnd = measurement.AfterTo;
        Outcome = outcome;
        _measuredEntries.AddRange(measurement.Entries);
        return true;
    }

    // Closed states are those a later citation must argue its way out of; a closed-unmerged issue counts as a dismissal.
    private bool IsClosed => State is SuggestionState.Dismissed
        or SuggestionState.ClosedUnmerged
        or SuggestionState.Withdrawn
        or SuggestionState.Stale;

    private bool AwaitsVetting(Guid vettingId) =>
        State == SuggestionState.Vetting && CurrentVettingId == vettingId;

    private void RequestVetting()
    {
        Guid vettingId = Guid.CreateVersion7();
        CurrentVettingId = vettingId;
        AddIntegrationEvent(new SuggestionVettingRequested(Id.Value, vettingId, Round));
    }

    private void EndVetting()
    {
        CurrentVettingId = null;
        VettingAttempts = 0;
        VettingFailureReason = null;
    }

    private void Rework(VettingVerdict.Reworked verdict, Guid workerRunId, DateTimeOffset at)
    {
        SuggestionRework rework = verdict.Rework;
        MonitoredRepositoryId? target = rework.Target == ReworkTarget.Foundry ? null : RepositoryOfEvidence(rework.Evidence);

        _versions.Add(SuggestionVersion.Reworked(Round + 1, rework, target, verdict.Reason, workerRunId, at));
        TargetRepositoryId = target;
        Title = rework.Title;
        Summary = rework.Summary;
        Change = rework.Change;
        AcceptanceCriteria = rework.AcceptanceCriteria;
        VettingAttempts = 0;
        VettingFailureReason = null;
        RequestVetting();
    }

    // The repository all the evidence the rework keeps comes from; the current target when it names none or several.
    private MonitoredRepositoryId? RepositoryOfEvidence(IReadOnlyList<string> evidence)
    {
        IEnumerable<EvidenceSnapshot> kept = evidence.Count == 0
            ? CitedEntries
            : CitedEntries.Where(e => evidence.Contains(e.EntryId, StringComparer.Ordinal));

        List<MonitoredRepositoryId> repositories = [.. kept
            .Where(e => e.RepositoryId is not null)
            .Select(e => e.RepositoryId!.Value)
            .Distinct()];

        return repositories.Count == 1 ? repositories[0] : TargetRepositoryId;
    }

    private bool IsFilingPending(DateTimeOffset at) =>
        FilingStatus == ValueObjects.FilingStatus.Requested && at - FilingRequestedAt < PendingRequestExpiry;

    private List<Guid> NewRunIds(IReadOnlyList<EvidenceSnapshot> evidence)
    {
        HashSet<Guid> earlier = [.. _sightings.SelectMany(s => s.RunIds)];
        return [.. evidence.SelectMany(e => e.RunIds).Distinct().Where(runId => !earlier.Contains(runId))];
    }

    private bool TryMove(SuggestionState from, SuggestionState to, DateTimeOffset at, string reason, Guid? workerRunId = null)
    {
        if (State != from)
        {
            return false;
        }

        MoveTo(to, at, reason, workerRunId);
        return true;
    }

    private void MoveTo(SuggestionState to, DateTimeOffset at, string reason, Guid? workerRunId)
    {
        _stateHistory.Add(SuggestionStateChange.Record(State, to, at, reason, workerRunId));
        State = to;
        StateChangedAt = at;
    }
}
