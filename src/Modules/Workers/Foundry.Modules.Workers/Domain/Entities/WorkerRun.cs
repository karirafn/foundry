using System.Linq.Expressions;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.Entities;

public abstract class WorkerRun : AggregateRoot<WorkerRunId>, IStateMachine<WorkerRun>
{
    /// <summary>
    /// Whether a run holds a Worker Slot. A slot bounds concurrent Claude token use, so only a run that is starting or
    /// running <c>claude</c> holds one; once its container stops, publishing and any other <see cref="UnpublishedRun"/>
    /// state hold none.
    /// </summary>
    public static readonly Expression<Func<WorkerRun, bool>> HoldsSlot = r => r is StartingRun || r is ActiveRun;

    // Private parameterless constructor for EF Core materialization.
    protected WorkerRun() : base(WorkerRunId.New())
    {
    }

    protected WorkerRun(WorkerRunId id, IssueId? issueId, DateTimeOffset createdAt, WorkerRole role, string? image) : base(id)
    {
        ArgumentNullException.ThrowIfNull(role);
        if ((issueId is null) != (role.SubjectKind == RunSubjectKind.None))
        {
            throw new ArgumentException(
                $"A '{role.Name}' run's subject is {role.SubjectKind}; it holds an issue id exactly when its subject is an issue.",
                nameof(issueId));
        }

        IssueId = issueId;
        SubjectKind = role.SubjectKind;
        CreatedAt = createdAt;
        Role = role;
        Image = image;
    }

    /// <summary>
    /// The issue the run works on or reads; <see langword="null"/> exactly when <see cref="SubjectKind"/> is
    /// <see cref="RunSubjectKind.None"/>.
    /// </summary>
    public IssueId? IssueId { get; private set; }

    /// <summary>
    /// The issue of a run that has one. Only code reached by an issue's run reads it: a run with no issue never
    /// publishes, never reports to an issue and is never listed for one.
    /// </summary>
    public IssueId SubjectIssueId =>
        IssueId ?? throw new InvalidOperationException($"Worker run {Id} is a '{Role.Name}' run and belongs to no issue.");

    /// <summary>What the run is for: a claimed issue, a finished issue it never claimed, or no issue at all.</summary>
    public RunSubjectKind SubjectKind { get; private set; } = RunSubjectKind.ClaimedIssue;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The role the run was dispatched with (ADR 0095).</summary>
    public WorkerRole Role { get; private set; } = WorkerRole.Implement;

    /// <summary>
    /// The worker image the run was dispatched on: the tag, pinned to the image ID when known
    /// (<c>tag@sha256:...</c>). <see langword="null"/> for runs recorded before images were.
    /// </summary>
    public string? Image { get; private set; }

    /// <summary>
    /// The kind of dispatch context the run was claimed with; <see langword="null"/> for a run begun without a claim
    /// and for runs recorded before kinds were.
    /// </summary>
    public DispatchContextKind? Kind { get; private set; }

    /// <summary>
    /// The commit of the Foundry build that claimed the run, read from its informational version;
    /// <see langword="null"/> when that build carried none and for runs recorded before commits were.
    /// </summary>
    public string? FoundryCommit { get; private set; }

    /// <summary>
    /// How the run's verdict (ADR 0094) was read. Recorded on the terminal run of a run that exited 0 and whose role
    /// has a verdict; <see langword="null"/> otherwise.
    /// </summary>
    public RunVerdictStatus? VerdictStatus { get; private set; }

    /// <summary>The questions of a <see cref="RunVerdictStatus.NeedsInput"/> verdict; <see langword="null"/> otherwise.</summary>
    public IReadOnlyList<InputQuestion>? VerdictQuestions { get; private set; }

    /// <summary>
    /// The friction the run's verdict reported (untrusted model text), empty when it reported none. Recorded only when
    /// the role's typed parser accepted the verdict; <see langword="null"/> (unknown) otherwise and for runs recorded
    /// before verdicts reported friction.
    /// </summary>
    public IReadOnlyList<FrictionItem>? Friction { get; private set; }

    /// <summary>The run's recorded verdict, or <see langword="null"/> when none was recorded.</summary>
    public RunVerdict? Verdict =>
        VerdictStatus is { } status ? RunVerdict.FromStored(status, VerdictQuestions, Friction) : null;

    /// <summary>
    /// Whether the run was started by Continue without answer (ADR 0096): it may not send its issue straight back to
    /// awaiting input, so a <c>needs_input</c> verdict is refused and the fact-based outcome applies.
    /// </summary>
    public bool RefusesNeedsInput { get; private set; }

    /// <summary>
    /// Whether the run returned a <c>needs_input</c> verdict that was refused because the run was started by Continue
    /// without answer: the refusal as recorded on the run.
    /// </summary>
    public bool NeedsInputRefused => RefusesNeedsInput && VerdictStatus == RunVerdictStatus.NeedsInput;

    /// <summary>Whether the run asks for input: a <c>needs_input</c> verdict that was not refused.</summary>
    public bool AsksForInput => VerdictStatus == RunVerdictStatus.NeedsInput && !RefusesNeedsInput;

    /// <summary>The default branch's head the run started from (ADR 0100); <see langword="null"/> before it was prepared.</summary>
    public CommitSha? BaseDefaultBranchHead { get; private set; }

    /// <summary>The run's existing branch head it started from; <see langword="null"/> for a run with none.</summary>
    public CommitSha? BaseRunBranchHead { get; private set; }

    /// <summary>
    /// The run's base as the Publisher's Prepare mode reported it, or <see langword="null"/> for a run that never
    /// reached Prepare (or was recorded before runs had a base).
    /// </summary>
    public RunBase? Base => BaseDefaultBranchHead is { } defaultBranchHead ? new RunBase(defaultBranchHead, BaseRunBranchHead) : null;

    /// <summary>
    /// The repository the Publisher prepared the run's base from; <see langword="null"/> for a run that never reached a
    /// successful Prepare (or was recorded before this was kept). A host-pause probe tries the most recently prepared
    /// repositories on a host first.
    /// </summary>
    public MonitoredRepositoryId? PreparedRepositoryId { get; private set; }

    /// <summary>
    /// When starting the run was attempted; <see langword="null"/> until then. Every later state keeps it, so a terminal
    /// run still shows how far it got.
    /// </summary>
    public DateTimeOffset? StartAttemptedAt { get; private set; }

    /// <summary>
    /// How long the Publisher's Prepare took for the run, in milliseconds, whether it succeeded or failed;
    /// <see langword="null"/> for a run that never ran Prepare (or was recorded before this was kept).
    /// </summary>
    public long? PrepareMs { get; private set; }

    /// <summary>
    /// How long the dependency scan of a review run took, in milliseconds, whether it returned or failed;
    /// <see langword="null"/> for a run that did not scan (no dependency manifest changed, or not a review) and for runs
    /// recorded before this was kept.
    /// </summary>
    public long? DependencyScanMs { get; private set; }

    protected void StoreStartAttemptedAt(DateTimeOffset attemptedAt)
    {
        StartAttemptedAt = attemptedAt;
    }

    protected void StorePrepareDuration(TimeSpan duration)
    {
        PrepareMs = (long)duration.TotalMilliseconds;
    }

    protected void StoreDependencyScanDuration(TimeSpan duration)
    {
        DependencyScanMs = (long)duration.TotalMilliseconds;
    }

    /// <summary>The branch head Foundry pushed when it published the run (ADR 0100); <see langword="null"/> when it pushed nothing.</summary>
    public CommitSha? PublishedHead { get; private set; }

    /// <summary>The commits the run's branch held beyond the default branch once the run was published.</summary>
    public int? PublishedBranchCommitCount { get; private set; }

    /// <summary>
    /// The hash of the pull request body Foundry last wrote for this run (ADR 0100); <see langword="null"/> when it
    /// wrote none. A later run of the issue replaces the body only while the live body still hashes to it.
    /// </summary>
    public PullRequestBodyHash? PullRequestBodyHash { get; private set; }

    protected void StorePullRequestBodyHash(PullRequestBodyHash? pullRequestBodyHash)
    {
        PullRequestBodyHash = pullRequestBodyHash;
    }

    /// <summary>The side branch the run's work went to because its own branch diverged; <see langword="null"/> otherwise.</summary>
    public BranchName? DivergedSideBranch { get; private set; }

    /// <summary>
    /// Why the run's work went to <see cref="DivergedSideBranch"/>; <see langword="null"/> when it did not diverge, or for a run
    /// recorded before the reason was kept (read as <see cref="BranchDivergenceReason.BranchMoved"/>).
    /// </summary>
    public BranchDivergenceReason? DivergenceReason { get; private set; }

    /// <summary>The side branch the run's work went to and why; <see langword="null"/> when it went to its own branch.</summary>
    public BranchDivergence? Divergence =>
        DivergedSideBranch is { } sideBranch
            ? new BranchDivergence(sideBranch, DivergenceReason ?? BranchDivergenceReason.BranchMoved)
            : null;

    /// <summary>The files the Diff gate reverted before it pushed the run (#788); empty when it reverted none.</summary>
    public IReadOnlyList<RevertedFile> RevertedFiles { get; private set; } = [];

    /// <summary>
    /// The Diff gate's generic findings (#956, ADR 0107): matches of a generic pattern that the Publisher pushed with the
    /// run for review in its pull request; empty when it found none. They never block and are never confirmed.
    /// </summary>
    public IReadOnlyList<SecretFinding> GenericFindings { get; private set; } = [];

    /// <summary>
    /// The run's Screenshot Set (ADR 0136): each screenshot its verdict listed, attached to the pull request or not, in the
    /// verdict's order; empty when it listed none or did not publish.
    /// </summary>
    public IReadOnlyList<Screenshot> Screenshots { get; private set; } = [];

    /// <summary>
    /// The secret findings an operator confirmed as false positives (#899), so the Publisher suppresses exactly these;
    /// empty when the run was never confirmed. Each confirmation adds to the set, so a re-block never un-suppresses an
    /// earlier finding.
    /// </summary>
    public IReadOnlyList<SecretFinding> ConfirmedFindings { get; private set; } = [];

    /// <summary>When an operator last confirmed the run's findings as false positives; <see langword="null"/> when never.</summary>
    public DateTimeOffset? FalsePositivesConfirmedAt { get; private set; }

    /// <summary>The run's confirmation, or <see langword="null"/> when no finding was ever confirmed.</summary>
    public FalsePositiveConfirmation? FalsePositiveConfirmation =>
        FalsePositivesConfirmedAt is { } confirmedAt && ConfirmedFindings.Count > 0
            ? new FalsePositiveConfirmation(ConfirmedFindings, confirmedAt)
            : null;

    /// <summary>
    /// The numbers of the open issues Foundry supplied in the run's Tracker Context at dispatch, before prompt fitting;
    /// <see langword="null"/> for a run that recorded none.
    /// </summary>
    public IReadOnlyList<int>? SuppliedOpenIssueNumbers { get; private set; }

    /// <summary>
    /// The facts code computed for a review run at dispatch (ADR 0114), against which its verdict is checked;
    /// <see langword="null"/> for any other run.
    /// </summary>
    public SuppliedReviewFacts? SuppliedReviewFacts { get; private set; }

    /// <summary>
    /// The valid verdict a review run returned, with the outcome code derived from it (ADR 0113); <see langword="null"/>
    /// for any other run and for a review that ended without a valid verdict.
    /// </summary>
    public RecordedReviewVerdict? ReviewVerdict { get; private set; }

    /// <summary>
    /// The fingerprint of the spec the issue body Foundry supplied at dispatch states; a triage run's completion records
    /// it on the issue as the spec it judged. <see langword="null"/> for a run that recorded none.
    /// </summary>
    public SpecHash? SuppliedSpecHash { get; private set; }

    protected void StoreSuppliedSpecHash(SpecHash? suppliedSpecHash)
    {
        SuppliedSpecHash = suppliedSpecHash;
    }

    protected void StoreSuppliedReviewFacts(SuppliedReviewFacts? suppliedReviewFacts)
    {
        SuppliedReviewFacts = suppliedReviewFacts;
    }

    /// <summary>
    /// The facts a postmortem run was supplied at dispatch, in input order, which its verdict cites;
    /// <see langword="null"/> for any other run.
    /// </summary>
    public IReadOnlyList<PostmortemFact>? SuppliedPostmortemFacts { get; private set; }

    protected void StoreSuppliedPostmortemFacts(IReadOnlyList<PostmortemFact>? facts)
    {
        SuppliedPostmortemFacts = facts;
    }

    /// <summary>
    /// The suggestions a postmortem run was supplied at dispatch, by short id, which its sighting cites;
    /// <see langword="null"/> for any other run, and for a postmortem started before suggestions were supplied.
    /// </summary>
    public IReadOnlyList<PostmortemSuggestionRef>? SuppliedPostmortemSuggestions { get; private set; }

    protected void StoreSuppliedPostmortemSuggestions(IReadOnlyList<PostmortemSuggestionRef>? suggestions)
    {
        SuppliedPostmortemSuggestions = suggestions;
    }

    /// <summary>The audit a retrospective run was begun for; <see langword="null"/> for any other run.</summary>
    public Guid? AuditId { get; private set; }

    protected void StoreAuditId(Guid auditId)
    {
        AuditId = auditId;
    }

    /// <summary>The suggestion a vetting run judges; <see langword="null"/> for any other run.</summary>
    public Guid? SuggestionId { get; private set; }

    /// <summary>The vetting request a vetting run serves, carried back on its verdict or failure; <see langword="null"/> for any other run.</summary>
    public Guid? VettingId { get; private set; }

    protected void StoreVetting(Guid suggestionId, Guid vettingId)
    {
        SuggestionId = suggestionId;
        VettingId = vettingId;
    }

    /// <summary>
    /// The <c>entry_id</c> values of the evidence a vetting run was supplied, which a rework may cite;
    /// <see langword="null"/> for any other run.
    /// </summary>
    public IReadOnlyList<string>? SuppliedEvidenceIds { get; private set; }

    protected void StoreSuppliedEvidenceIds(IReadOnlyList<string>? evidenceIds)
    {
        SuppliedEvidenceIds = evidenceIds;
    }

    /// <summary>
    /// Why a vetting run read no checkout of the repository its suggestion targets (e.g. <c>repository_removed</c>);
    /// <see langword="null"/> when it read one, when the suggestion targets Foundry, and for any other run.
    /// </summary>
    public string? TargetUnavailableReason { get; private set; }

    protected void StoreTargetUnavailableReason(string? reason)
    {
        TargetUnavailableReason = reason;
    }

    /// <summary>
    /// The Foundry source a retrospective run read: the commit and the paths of its tree, against which the verdict's
    /// <c>files</c> are checked. <see langword="null"/> for any other run and for a retrospective that read the packet only.
    /// </summary>
    public RetrospectiveSourceFacts? SuppliedSource { get; private set; }

    protected void StoreSuppliedSource(RetrospectiveSourceFacts? source)
    {
        SuppliedSource = source;
    }

    protected void RecordReviewVerdict(RecordedReviewVerdict? reviewVerdict)
    {
        ReviewVerdict = reviewVerdict;
    }

    /// <summary>
    /// The hash of the run's Run Source Token (ADR 0112), minted when the run begins and kept through every state;
    /// <see langword="null"/> for a run recorded before runs had one.
    /// </summary>
    public RunSourceTokenHash? SourceTokenHash { get; private set; }

    protected void StoreSourceTokenHash(RunSourceTokenHash sourceTokenHash)
    {
        SourceTokenHash = sourceTokenHash;
    }

    /// <summary>
    /// The toolchain the run's container reported when it started (ADR 0109). <see langword="null"/> for a run whose
    /// container reported none (bootstrap failed first, or the line was missing or malformed) and for runs recorded
    /// before runs kept it.
    /// </summary>
    public Toolchain? Toolchain { get; private set; }

    /// <summary>
    /// The failed tool calls and missing binaries counted from the run's transcript when it was captured; kept after the
    /// transcript is pruned. <see langword="null"/> when no transcript was captured (the container was gone, its log was
    /// empty or unreadable, or the run never became active) and for runs recorded before runs kept them.
    /// </summary>
    public ToolErrorCounts? ToolErrors { get; private set; }

    /// <summary>
    /// The Language Rules and Language Skills the run loaded, and the Language Rules that failed, from its
    /// <c>FOUNDRY_LANGUAGE_RULES</c> line. <see langword="null"/> (unknown, not none) for a run whose captured log held
    /// no valid line (a role without Language Rules, a run stopped before it finalized, no captured log) and for runs
    /// recorded before runs kept them.
    /// </summary>
    public LanguageLoads? LanguageLoads =>
        LanguageLoads.FromStored(LanguageRulesLoaded, LanguageSkillsLoaded, LanguageRulesFailed);

    // The stored form of LanguageLoads: written together by StoreLanguageLoads, so all three are null or none is.
    internal IReadOnlyList<string>? LanguageRulesLoaded { get; private set; }

    internal IReadOnlyList<string>? LanguageSkillsLoaded { get; private set; }

    internal IReadOnlyList<string>? LanguageRulesFailed { get; private set; }

    /// <summary>
    /// The Implement Demand an implement run was dispatched with, the effective demand at claim time;
    /// <see langword="null"/> for a triage or review run and for runs recorded before runs kept it.
    /// </summary>
    public ImplementDemand? Demand { get; private set; }

    /// <summary>
    /// Whether the run owed its pull request a screenshot set: <see cref="Contracts.ScreenshotRequirement.Required"/>
    /// exactly when its prompt asked for one. <see langword="null"/> for a run that never built an implement prompt and
    /// for runs recorded before runs kept it; both read as <see cref="Contracts.ScreenshotRequirement.None"/>.
    /// </summary>
    public ScreenshotRequirement? ScreenshotRequirement { get; private set; }

    /// <summary>
    /// The description items triage listed that the run's prompt asked it to answer, item <c>Dn</c> at index n - 1.
    /// <see langword="null"/> for a run that owed none and for runs recorded before runs kept them.
    /// </summary>
    public IReadOnlyList<string>? DescriptionItems { get; private set; }

    /// <summary>
    /// The model written to the run's managed settings, empty when none was written so the account default applied;
    /// <see langword="null"/> for runs recorded before runs kept it.
    /// </summary>
    public string? Model { get; private set; }

    /// <summary>
    /// The effort written to the run's managed settings, empty when none was (always for triage and review);
    /// <see langword="null"/> for runs recorded before runs kept it.
    /// </summary>
    public string? Effort { get; private set; }

    /// <summary>
    /// The plan usage the first <c>rate_limit_event</c> in the run's output reported; <see langword="null"/> when none
    /// reported it (an API-key account, an older CLI, a run that ended before its first event, or a run whose full
    /// log could not be read).
    /// </summary>
    public PlanUsage? PlanUsageAtStart { get; private set; }

    /// <summary>The plan usage the last <c>rate_limit_event</c> in the run's output reported; null exactly when <see cref="PlanUsageAtStart"/> is.</summary>
    public PlanUsage? PlanUsageAtEnd { get; private set; }

    protected void StoreRunModel(RunModel runModel)
    {
        ArgumentNullException.ThrowIfNull(runModel);
        if (runModel.Demand is not null && Role != WorkerRole.Implement)
        {
            throw new ArgumentException($"Only an implement run has a demand; this run's role is '{Role.Name}'.", nameof(runModel));
        }

        Demand = runModel.Demand;
        Model = runModel.Model;
        Effort = runModel.Effort;
    }

    protected void StoreScreenshotRequirement(ScreenshotRequirement screenshotRequirement)
    {
        ScreenshotRequirement = screenshotRequirement;
    }

    protected void StoreDescriptionItems(IReadOnlyList<string> descriptionItems)
    {
        DescriptionItems = descriptionItems;
    }

    protected void StorePlanUsage(RunPlanUsage? planUsage)
    {
        PlanUsageAtStart = planUsage?.AtStart;
        PlanUsageAtEnd = planUsage?.AtEnd;
    }

    protected void StoreSuppliedOpenIssueNumbers(IReadOnlyList<int>? suppliedOpenIssueNumbers)
    {
        SuppliedOpenIssueNumbers = suppliedOpenIssueNumbers;
    }

    protected void StoreToolchain(Toolchain? toolchain)
    {
        Toolchain = toolchain;
    }

    protected void StoreToolErrors(ToolErrorCounts? toolErrors)
    {
        ToolErrors = toolErrors;
    }

    protected void StoreLanguageLoads(LanguageLoads? languageLoads)
    {
        LanguageRulesLoaded = languageLoads?.Loaded;
        LanguageSkillsLoaded = languageLoads?.Skills;
        LanguageRulesFailed = languageLoads?.Failed;
    }

    protected void RefuseNeedsInput()
    {
        RefusesNeedsInput = true;
    }

    protected void RecordClaimOrigin(DispatchContextKind? kind, string? foundryCommit)
    {
        Kind = kind;
        FoundryCommit = foundryCommit;
    }

    protected void RecordPublishFacts(
        CommitSha? pushedHead,
        int? branchCommitCount,
        BranchDivergence? divergence,
        IReadOnlyList<RevertedFile> revertedFiles,
        IReadOnlyList<SecretFinding> genericFindings,
        IReadOnlyList<Screenshot> screenshots)
    {
        ArgumentNullException.ThrowIfNull(revertedFiles);
        ArgumentNullException.ThrowIfNull(genericFindings);
        ArgumentNullException.ThrowIfNull(screenshots);

        PublishedHead = pushedHead;
        PublishedBranchCommitCount = branchCommitCount;
        DivergedSideBranch = divergence?.SideBranch;
        DivergenceReason = divergence?.Reason;
        RevertedFiles = revertedFiles;
        GenericFindings = genericFindings;
        Screenshots = screenshots;
    }

    /// <summary>Adds <paramref name="findings"/> to the confirmed set, keeping each finding once.</summary>
    protected void ConfirmFindings(IReadOnlyList<SecretFinding> findings, DateTimeOffset confirmedAt)
    {
        ArgumentNullException.ThrowIfNull(findings);
        if (findings.Count == 0)
        {
            throw new ArgumentException("A confirmation confirms at least one finding.", nameof(findings));
        }

        ConfirmedFindings = [.. ConfirmedFindings.Concat(findings).Distinct()];
        FalsePositivesConfirmedAt = confirmedAt;
    }

    protected void CarryConfirmationFrom(WorkerRun source)
    {
        ArgumentNullException.ThrowIfNull(source);

        ConfirmedFindings = source.ConfirmedFindings;
        FalsePositivesConfirmedAt = source.FalsePositivesConfirmedAt;
    }

    protected void RecordBase(RunBase? runBase, MonitoredRepositoryId? preparedRepositoryId)
    {
        BaseDefaultBranchHead = runBase?.DefaultBranchHead;
        BaseRunBranchHead = runBase?.RunBranchHead;
        PreparedRepositoryId = preparedRepositoryId;
    }

    protected void CarryDispatchFactsFrom(WorkerRun source)
    {
        ArgumentNullException.ThrowIfNull(source);

        RecordBase(source.Base, source.PreparedRepositoryId);
        StoreSuppliedOpenIssueNumbers(source.SuppliedOpenIssueNumbers);
        StoreSuppliedReviewFacts(source.SuppliedReviewFacts);
        StoreSuppliedPostmortemFacts(source.SuppliedPostmortemFacts);
        StoreSuppliedPostmortemSuggestions(source.SuppliedPostmortemSuggestions);
        AuditId = source.AuditId;
        SuggestionId = source.SuggestionId;
        VettingId = source.VettingId;
        SuppliedEvidenceIds = source.SuppliedEvidenceIds;
        TargetUnavailableReason = source.TargetUnavailableReason;
        SuppliedSource = source.SuppliedSource;
        StoreSuppliedSpecHash(source.SuppliedSpecHash);
        SourceTokenHash = source.SourceTokenHash;
        StoreToolchain(source.Toolchain);
        StoreToolErrors(source.ToolErrors);
        StoreLanguageLoads(source.LanguageLoads);
        Demand = source.Demand;
        ScreenshotRequirement = source.ScreenshotRequirement;
        DescriptionItems = source.DescriptionItems;
        Model = source.Model;
        Effort = source.Effort;
        PlanUsageAtStart = source.PlanUsageAtStart;
        PlanUsageAtEnd = source.PlanUsageAtEnd;
        RefusesNeedsInput = source.RefusesNeedsInput;
        Kind = source.Kind;
        FoundryCommit = source.FoundryCommit;
        StartAttemptedAt = source.StartAttemptedAt;
        PrepareMs = source.PrepareMs;
        DependencyScanMs = source.DependencyScanMs;
    }

    // Called by every terminal state after CarryDispatchFactsFrom: the review verdict was checked before the run ended
    // (ADR 0143), so the excerpt text is dropped rather than kept in every finished run's row.
    protected void DiscardPipelineExcerpts()
    {
        StoreSuppliedReviewFacts(SuppliedReviewFacts?.WithoutExcerpts());
    }

    protected void RecordVerdict(RunVerdict? verdict)
    {
        VerdictStatus = verdict?.Status;
        VerdictQuestions = verdict is { Questions.Count: > 0 } ? verdict.Questions : null;
        Friction = verdict?.Friction;
    }
}
