using System.Text.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

file static class WorkerRunValueConverters
{
    internal const int BranchNameMaxLength = 500;

    // Shared by ActiveRun, CompletedRun and FailedRun: the request is carried into the terminal state.
    internal const string CancelRequestedAtColumn = "cancel_requested_at";

    // Shared by every state that reaches them and by CompletedRun and FailedRun, which keep the phase times a run reached.
    internal const string StartedAtColumn = "started_at";
    internal const string ExitedAtColumn = "exited_at";
    internal const string PublishedAtColumn = "published_at";

    // Shared by UnpublishedRun and by CompletedRun and FailedRun, which keep what the run published.
    internal const string PullRequestSummaryColumn = "pull_request_summary";
    internal const int PullRequestSummaryMaxLength = 1000;

    private static readonly JsonSerializerOptions SubjectsJsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly ValueConverter<IReadOnlyList<string>, string> SubjectsConverter = new(
        subjects => JsonSerializer.Serialize(subjects, SubjectsJsonOptions),
        json => JsonSerializer.Deserialize<List<string>>(json, SubjectsJsonOptions) ?? new List<string>());

    private static readonly ValueComparer<IReadOnlyList<string>> SubjectsComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        subjects => subjects.Aggregate(0, (hash, subject) => HashCode.Combine(hash, subject)),
        subjects => subjects.ToList());

    internal static void ConfigurePublishedCommitSubjects(PropertyBuilder<IReadOnlyList<string>> property) =>
        property
            .HasConversion(SubjectsConverter, SubjectsComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("published_commit_subjects");

    private static readonly ValueConverter<RunPullRequestDescription?, string?> PullRequestDescriptionConverter = new(
        description => description == null ? null : JsonSerializer.Serialize(description, SubjectsJsonOptions),
        json => json == null ? null : JsonSerializer.Deserialize<RunPullRequestDescription>(json, SubjectsJsonOptions));

    // Shared by UnpublishedRun and by CompletedRun and FailedRun, which keep the draft for a later revision run.
    internal static void ConfigurePullRequestDescriptionDraft(PropertyBuilder<RunPullRequestDescription?> property) =>
        property
            .HasConversion(PullRequestDescriptionConverter)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("pull_request_description");

    internal static readonly ValueConverter<BranchName, string> BranchNameConverter = new(
        bn => bn.Value,
        value => BranchName.From(value));

    internal static readonly ValueConverter<CommitSha, string> CommitShaConverter = new(
        sha => sha.Value,
        value => CommitSha.From(value));

    internal static readonly ValueConverter<MonitoredRepositoryId, Guid> MonitoredRepositoryIdConverter = new(
        id => id.Value,
        value => MonitoredRepositoryId.From(value));

    internal static readonly ValueConverter<IReadOnlyList<int>?, string> SuppliedOpenIssuesConverter = new(
        numbers => JsonSerializer.Serialize(numbers, JsonSerializerOptions.Default),
        json => DeserializeSuppliedOpenIssues(json));

    internal static readonly ValueComparer<IReadOnlyList<int>?> SuppliedOpenIssuesComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        numbers => numbers == null ? 0 : numbers.Aggregate(0, (hash, number) => HashCode.Combine(hash, number)),
        numbers => numbers == null ? null : numbers.ToList());

    private static List<int> DeserializeSuppliedOpenIssues(string json) =>
        JsonSerializer.Deserialize<List<int>>(json, JsonSerializerOptions.Default)
            ?? throw new InvalidOperationException("Failed to deserialize the supplied open issues.");
}

file static class RunVerdictValueConverters
{
    // Stored as the verdict schema's own tokens so the column reads the same as the run's structured_output.
    internal static readonly ValueConverter<RunVerdictStatus, string> StatusConverter = new(
        status => ToStored(status),
        value => FromStored(value));

    internal static readonly ValueConverter<IReadOnlyList<InputQuestion>?, string> QuestionsConverter = new(
        questions => InputQuestionJson.Serialize(questions!),
        json => DeserializeQuestions(json));

    internal static readonly ValueComparer<IReadOnlyList<InputQuestion>?> QuestionsComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        questions => questions == null ? 0 : questions.Aggregate(0, (hash, question) => HashCode.Combine(hash, question)),
        questions => questions == null ? null : questions.ToList());

    private static string ToStored(RunVerdictStatus status) => status switch
    {
        RunVerdictStatus.Done => "done",
        RunVerdictStatus.NeedsInput => "needs_input",
        RunVerdictStatus.Missing => "missing",
        RunVerdictStatus.Invalid => "invalid",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown verdict status."),
    };

    private static RunVerdictStatus FromStored(string value) => value switch
    {
        "done" => RunVerdictStatus.Done,
        "needs_input" => RunVerdictStatus.NeedsInput,
        "missing" => RunVerdictStatus.Missing,
        "invalid" => RunVerdictStatus.Invalid,
        _ => throw new InvalidOperationException($"Unknown stored verdict status: {value}"),
    };

    private static IReadOnlyList<InputQuestion> DeserializeQuestions(string json) => InputQuestionJson.Deserialize(json);
}

public sealed class WorkerRunConfiguration : IEntityTypeConfiguration<WorkerRun>
{
    private const int DiscriminatorMaxLength = 20;
    private const int RoleMaxLength = 50;
    private const int ImageMaxLength = 500;
    private const int KindMaxLength = 32;
    private const int VerdictStatusMaxLength = 20;
    private const int CommitShaMaxLength = 64;
    private const int DivergenceReasonMaxLength = 30;
    private const int SourceTokenHashMaxLength = 64;

    private const int SpecHashMaxLength = 64;
    private const int TargetUnavailableReasonMaxLength = 200;
    private const int PullRequestBodyHashMaxLength = 64;

    private static readonly ValueConverter<BranchDivergenceReason, string> DivergenceReasonConverter = new(
        reason => BranchDivergenceReasonTokens.ToToken(reason),
        token => DivergenceReasonFromStored(token));

    private const string RequiredScreenshotsToken = "required";
    private const string NoScreenshotsToken = "none";
    private const int ScreenshotRequirementMaxLength = 20;

    private static readonly ValueConverter<ScreenshotRequirement, string> ScreenshotRequirementConverter = new(
        requirement => requirement == ScreenshotRequirement.Required ? RequiredScreenshotsToken : NoScreenshotsToken,
        token => token == RequiredScreenshotsToken ? ScreenshotRequirement.Required : ScreenshotRequirement.None);

    private static BranchDivergenceReason DivergenceReasonFromStored(string token) =>
        BranchDivergenceReasonTokens.FromToken(token)
            ?? throw new InvalidOperationException($"Unknown stored divergence reason: {token}");

    public void Configure(EntityTypeBuilder<WorkerRun> builder)
    {
        builder.ToTable("worker_runs", t =>
        {
            t.HasCheckConstraint(
                "ck_worker_runs_subject_issue_id",
                "(subject_kind = 'none' AND issue_id IS NULL) OR (subject_kind <> 'none' AND issue_id IS NOT NULL)");

            t.HasCheckConstraint(
                "ck_worker_runs_active_container_id",
                "state <> 'active' OR container_id IS NOT NULL");

            t.HasCheckConstraint(
                "ck_worker_runs_active_started_at",
                "state <> 'active' OR started_at IS NOT NULL");

            t.HasCheckConstraint(
                "ck_worker_runs_completed_exit_code",
                "state <> 'completed' OR exit_code IS NOT NULL");

            t.HasCheckConstraint(
                "ck_worker_runs_completed_completed_at",
                "state <> 'completed' OR completed_at IS NOT NULL");

            t.HasCheckConstraint(
                "ck_worker_runs_failed_reason",
                "state <> 'failed' OR reason IS NOT NULL");

            t.HasCheckConstraint(
                "ck_worker_runs_failed_failed_at",
                "state <> 'failed' OR failed_at IS NOT NULL");
        });

        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id)
            .HasConversion(new StronglyTypedIdValueConverter<WorkerRunId>())
            .HasColumnName("id");

        builder.Property(r => r.IssueId)
            .HasConversion(new StronglyTypedIdValueConverter<IssueId>())
            .HasColumnName("issue_id");

        builder.Property(r => r.SubjectKind)
            .HasConversion(new ValueConverter<RunSubjectKind, string>(
                kind => RunSubjectKindTokens.ToToken(kind),
                token => RunSubjectKindTokens.FromToken(token)))
            .HasMaxLength(KindMaxLength)
            .IsUnicode(false)
            .IsRequired()
            .HasColumnName("subject_kind");

        builder.Property(r => r.AuditId)
            .HasColumnName("audit_id");

        builder.Property(r => r.SuggestionId)
            .HasColumnName("suggestion_id");

        builder.Property(r => r.VettingId)
            .HasColumnName("vetting_id");

        builder.Property(r => r.SuppliedEvidenceIds)
            .HasConversion(new ValueConverter<IReadOnlyList<string>?, string?>(
                ids => ids == null ? null : JsonSerializer.Serialize(ids, OutboxSerializerOptions.Default),
                value => value == null ? null : JsonSerializer.Deserialize<List<string>>(value, OutboxSerializerOptions.Default)))
            .Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<string>?>(
                (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
                ids => ids == null ? 0 : ids.Count,
                ids => ids));
        builder.Property(r => r.SuppliedEvidenceIds)
            .HasColumnType("TEXT")
            .HasColumnName("supplied_evidence_ids");

        builder.Property(r => r.TargetUnavailableReason)
            .HasMaxLength(TargetUnavailableReasonMaxLength)
            .HasColumnName("target_unavailable_reason");

        builder.Property(r => r.SuppliedSource)
            .HasConversion(new ValueConverter<RetrospectiveSourceFacts?, string?>(
                source => source == null ? null : JsonSerializer.Serialize(source, OutboxSerializerOptions.Default),
                value => value == null ? null : JsonSerializer.Deserialize<RetrospectiveSourceFacts>(value, OutboxSerializerOptions.Default)))
            .HasColumnType("TEXT")
            .HasColumnName("supplied_source");

        builder.Property(r => r.CreatedAt)
            .HasColumnName("created_at");

        builder.Property(r => r.Role)
            .HasConversion(new ValueConverter<WorkerRole, string>(role => role.Name, name => WorkerRole.FromStored(name)))
            .HasMaxLength(RoleMaxLength)
            .IsUnicode(false)
            .IsRequired()
            .HasDefaultValue(WorkerRole.Implement)
            .HasColumnName("role");

        builder.Property(r => r.Image)
            .HasMaxLength(ImageMaxLength)
            .IsUnicode(false)
            .HasColumnName("image");

        builder.Property(r => r.Kind)
            .HasConversion(new ValueConverter<DispatchContextKind?, string?>(
                kind => kind!.Name,
                name => DispatchContextKind.FromStored(name!)))
            .HasMaxLength(KindMaxLength)
            .IsUnicode(false)
            .HasColumnName("kind");

        builder.Property(r => r.FoundryCommit)
            .HasMaxLength(CommitShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("foundry_commit");

        builder.Property(r => r.VerdictStatus)
            .HasConversion(RunVerdictValueConverters.StatusConverter)
            .HasMaxLength(VerdictStatusMaxLength)
            .IsUnicode(false)
            .HasColumnName("verdict_status");

        builder.Property(r => r.VerdictQuestions)
            .HasConversion(RunVerdictValueConverters.QuestionsConverter, RunVerdictValueConverters.QuestionsComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("verdict_questions");

        // The stored list is bounded by what Foundry supplies at dispatch: at most the open-issue index cap
        // (TrackerContextReader.MaxOpenIssues) plus the referenced-issue cap
        // (ReferencedIssueSelection.MaxReferencedIssues), never anything the model returns.
        builder.Property(r => r.SuppliedOpenIssueNumbers)
            .HasConversion(
                WorkerRunValueConverters.SuppliedOpenIssuesConverter,
                WorkerRunValueConverters.SuppliedOpenIssuesComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("supplied_open_issue_numbers");

        // Bounded by what Foundry computes at dispatch: the reviewed diff's paths and the issue's criteria. The CI
        // pipeline's log excerpts are kept only until the run ends; a completed or failed run's facts mark each such log
        // 'discarded' (ADR 0143). The Metrics Packet's pull request size and no-test-lines figures read these facts'
        // paths and added lines (IWorkerMetricsQueries.GetLatestReviewedChangesAsync), so pruning those changes the
        // figures silently.
        builder.Property(r => r.SuppliedReviewFacts)
            .HasConversion(ReviewValueConverters.SuppliedFactsConverter, ReviewValueConverters.SuppliedFactsComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("supplied_review_facts");

        builder.Property(r => r.SuppliedPostmortemFacts)
            .HasConversion(new ValueConverter<IReadOnlyList<PostmortemFact>?, string?>(
                facts => facts == null ? null : JsonSerializer.Serialize(facts, OutboxSerializerOptions.Default),
                value => value == null ? null : JsonSerializer.Deserialize<List<PostmortemFact>>(value, OutboxSerializerOptions.Default)))
            .Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<PostmortemFact>?>(
                (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
                facts => facts == null ? 0 : facts.Count,
                facts => facts));
        builder.Property(r => r.SuppliedPostmortemFacts)
            .HasColumnType("TEXT")
            .HasColumnName("supplied_postmortem_facts");

        builder.Property(r => r.SuppliedPostmortemSuggestions)
            .HasConversion(new ValueConverter<IReadOnlyList<PostmortemSuggestionRef>?, string?>(
                suggestions => suggestions == null ? null : JsonSerializer.Serialize(suggestions, OutboxSerializerOptions.Default),
                value => value == null ? null : JsonSerializer.Deserialize<List<PostmortemSuggestionRef>>(value, OutboxSerializerOptions.Default)))
            .Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<PostmortemSuggestionRef>?>(
                (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
                suggestions => suggestions == null ? 0 : suggestions.Count,
                suggestions => suggestions));
        builder.Property(r => r.SuppliedPostmortemSuggestions)
            .HasColumnType("TEXT")
            .HasColumnName("supplied_postmortem_suggestions");

        builder.Property(r => r.ReviewVerdict)
            .HasConversion(ReviewValueConverters.VerdictConverter, ReviewValueConverters.VerdictComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("review_verdict");

        builder.Property(r => r.Toolchain)
            .HasConversion(ToolchainValueConverters.OptionalConverter, ToolchainValueConverters.OptionalComparer)
            .HasColumnType("TEXT")
            .HasColumnName("toolchain");

        builder.Property(r => r.ToolErrors)
            .HasConversion(ToolErrorCountsValueConverters.OptionalConverter, ToolErrorCountsValueConverters.OptionalComparer)
            .HasColumnType("TEXT")
            .HasColumnName("tool_errors");

        builder.Ignore(r => r.LanguageLoads);

        builder.Property(r => r.LanguageRulesLoaded)
            .HasConversion(LanguageLoadsValueConverters.OptionalNamesConverter, LanguageLoadsValueConverters.OptionalNamesComparer)
            .HasColumnType("TEXT")
            .HasColumnName("language_rules_loaded");

        builder.Property(r => r.LanguageSkillsLoaded)
            .HasConversion(LanguageLoadsValueConverters.OptionalNamesConverter, LanguageLoadsValueConverters.OptionalNamesComparer)
            .HasColumnType("TEXT")
            .HasColumnName("language_skills_loaded");

        builder.Property(r => r.LanguageRulesFailed)
            .HasConversion(LanguageLoadsValueConverters.OptionalNamesConverter, LanguageLoadsValueConverters.OptionalNamesComparer)
            .HasColumnType("TEXT")
            .HasColumnName("language_rules_failed");

        builder.Property(r => r.Friction)
            .HasConversion(FrictionValueConverters.OptionalConverter, FrictionValueConverters.OptionalComparer)
            .HasColumnType("TEXT")
            .HasColumnName("friction");

        builder.Property(r => r.Demand)
            .HasConversion(ImplementTierSettingsConfiguration.DemandConverter)
            .HasMaxLength(ImplementTierSettingsConfiguration.DemandMaxLength)
            .IsUnicode(false)
            .HasColumnName("demand");

        builder.Property(r => r.ScreenshotRequirement)
            .HasConversion(ScreenshotRequirementConverter)
            .HasMaxLength(ScreenshotRequirementMaxLength)
            .IsUnicode(false)
            .HasColumnName("screenshot_requirement");

        builder.Property(r => r.DescriptionItems)
            .HasConversion(LanguageLoadsValueConverters.OptionalNamesConverter, LanguageLoadsValueConverters.OptionalNamesComparer)
            .HasColumnType("TEXT")
            .HasColumnName("description_items");

        builder.Property(r => r.Model)
            .HasMaxLength(WorkerRoleSettings.MaxModelLength)
            .IsUnicode(false)
            .HasColumnName("model");

        builder.Property(r => r.Effort)
            .HasMaxLength(ImplementTierSettingsConfiguration.EffortMaxLength)
            .IsUnicode(false)
            .HasColumnName("effort");

        builder.Property(r => r.PlanUsageAtStart)
            .HasConversion(PlanUsageValueConverters.OptionalConverter)
            .HasColumnType("TEXT")
            .HasColumnName("plan_usage_at_start");

        builder.Property(r => r.PlanUsageAtEnd)
            .HasConversion(PlanUsageValueConverters.OptionalConverter)
            .HasColumnType("TEXT")
            .HasColumnName("plan_usage_at_end");

        builder.Ignore(r => r.Verdict);

        builder.Property(r => r.RefusesNeedsInput)
            .HasColumnName("refuses_needs_input")
            .HasDefaultValue(false);

        builder.Ignore(r => r.NeedsInputRefused);
        builder.Ignore(r => r.AsksForInput);

        builder.Property(r => r.BaseDefaultBranchHead)
            .HasConversion(WorkerRunValueConverters.CommitShaConverter)
            .HasMaxLength(CommitShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("base_default_branch_head");

        builder.Property(r => r.BaseRunBranchHead)
            .HasConversion(WorkerRunValueConverters.CommitShaConverter)
            .HasMaxLength(CommitShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("base_run_branch_head");

        builder.Property(r => r.PreparedRepositoryId)
            .HasConversion(WorkerRunValueConverters.MonitoredRepositoryIdConverter)
            .HasColumnName("prepared_repository_id");

        builder.Ignore(r => r.Base);

        builder.Property(r => r.PublishedHead)
            .HasConversion(WorkerRunValueConverters.CommitShaConverter)
            .HasMaxLength(CommitShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("published_head");

        builder.Property(r => r.PublishedBranchCommitCount)
            .HasColumnName("published_branch_commit_count");

        builder.Property(r => r.PullRequestBodyHash)
            .HasConversion(new ValueConverter<PullRequestBodyHash?, string?>(
                hash => hash!.Value,
                value => PullRequestBodyHash.FromStored(value!)))
            .HasMaxLength(PullRequestBodyHashMaxLength)
            .IsUnicode(false)
            .HasColumnName("pull_request_body_hash");

        builder.Property(r => r.DivergedSideBranch)
            .HasConversion(WorkerRunValueConverters.BranchNameConverter)
            .HasMaxLength(WorkerRunValueConverters.BranchNameMaxLength)
            .IsUnicode(false)
            .HasColumnName("diverged_side_branch");

        builder.Property(r => r.DivergenceReason)
            .HasConversion(DivergenceReasonConverter)
            .HasMaxLength(DivergenceReasonMaxLength)
            .IsUnicode(false)
            .HasColumnName("divergence_reason");

        builder.Ignore(r => r.Divergence);

        builder.Property(r => r.RevertedFiles)
            .HasConversion(DiffGateValueConverters.RevertedFilesConverter, DiffGateValueConverters.RevertedFilesComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .IsRequired()
            .HasDefaultValue(Array.Empty<RevertedFile>())
            .HasColumnName("reverted_files");

        builder.Property(r => r.GenericFindings)
            .HasConversion(DiffGateValueConverters.SecretFindingsConverter, DiffGateValueConverters.SecretFindingsComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .IsRequired()
            .HasDefaultValue(Array.Empty<SecretFinding>())
            .HasColumnName("generic_findings");

        builder.Property(r => r.Screenshots)
            .HasConversion(ScreenshotValueConverters.SetConverter, ScreenshotValueConverters.SetComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .IsRequired()
            .HasDefaultValue(Array.Empty<Screenshot>())
            .HasColumnName("screenshots");

        builder.Property(r => r.ConfirmedFindings)
            .HasConversion(DiffGateValueConverters.SecretFindingsConverter, DiffGateValueConverters.SecretFindingsComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .IsRequired()
            .HasDefaultValue(Array.Empty<SecretFinding>())
            .HasColumnName("confirmed_findings");

        builder.Property(r => r.FalsePositivesConfirmedAt)
            .HasColumnName("false_positives_confirmed_at");

        builder.Ignore(r => r.FalsePositiveConfirmation);

        builder.Property(r => r.SourceTokenHash)
            .HasConversion(new ValueConverter<RunSourceTokenHash, string>(
                hash => hash.Value,
                value => RunSourceTokenHash.FromStored(value)))
            .HasMaxLength(SourceTokenHashMaxLength)
            .IsUnicode(false)
            .HasColumnName("source_token_hash");

        builder.HasIndex(r => r.SourceTokenHash)
            .HasDatabaseName("ix_worker_runs_source_token_hash");

        builder.Property(r => r.SuppliedSpecHash)
            .HasConversion(new ValueConverter<SpecHash?, string?>(
                hash => hash!.Value,
                value => SpecHash.From(value!)))
            .HasMaxLength(SpecHashMaxLength)
            .IsUnicode(false)
            .HasColumnName("supplied_spec_hash");

        builder.Property(r => r.StartAttemptedAt)
            .HasColumnName("start_attempted_at");

        builder.Property(r => r.PrepareMs)
            .HasColumnName("prepare_ms");

        builder.Property(r => r.DependencyScanMs)
            .HasColumnName("dependency_scan_ms");

        // A transition deletes the loaded state row and inserts the next one under the same id, so the loaded
        // state guards the delete: a writer whose state another writer replaced gets DbUpdateConcurrencyException
        // instead of overwriting the winner (ADR 0137).
        builder.Property<string>("state").IsConcurrencyToken();

        builder.HasDiscriminator<string>("state")
            .HasValue<StartingRun>("starting")
            .HasValue<ActiveRun>("active")
            .HasValue<PublishingRun>("publishing")
            .HasValue<PublishFailedRun>("publish_failed")
            .HasValue<PublishBlockedRun>("publish_blocked")
            .HasValue<CompletedRun>("completed")
            .HasValue<FailedRun>("failed")
            .IsComplete(true);

        builder.Property<string>("state")
            .HasMaxLength(DiscriminatorMaxLength)
            .HasColumnName("state");

        builder.HasIndex(r => r.IssueId)
            .HasDatabaseName("ix_worker_runs_issue_id");
    }
}

public sealed class StartingRunConfiguration : IEntityTypeConfiguration<StartingRun>
{
    public void Configure(EntityTypeBuilder<StartingRun> builder)
    {
        // The Run Source Token itself is never persisted (ADR 0112); the run keeps only its hash.
        builder.Ignore(r => r.SourceToken);

        // Serialized as the outbox serializes the IssueClaimed event that carries it, so the claim round-trips the
        // same way in both places.
        builder.Property(r => r.Claim)
            .HasConversion(new ValueConverter<ClaimedIssueDispatch?, string?>(
                claim => JsonSerializer.Serialize(claim, OutboxSerializerOptions.Default),
                value => JsonSerializer.Deserialize<ClaimedIssueDispatch>(value!, OutboxSerializerOptions.Default)))
            .HasColumnType("TEXT")
            .HasColumnName("claim");

        builder.Property(r => r.FinishedIssue)
            .HasConversion(new ValueConverter<FinishedIssueDispatch?, string?>(
                issue => JsonSerializer.Serialize(issue, OutboxSerializerOptions.Default),
                value => JsonSerializer.Deserialize<FinishedIssueDispatch>(value!, OutboxSerializerOptions.Default)))
            .HasColumnType("TEXT")
            .HasColumnName("finished_issue");

    }
}

public sealed class ActiveRunConfiguration : IEntityTypeConfiguration<ActiveRun>
{
    private const int ContainerIdMaxLength = 200;

    private static readonly ValueConverter<ContainerId, string> ContainerIdConverter = new(
        id => id.Value,
        value => ContainerId.From(value));

    public void Configure(EntityTypeBuilder<ActiveRun> builder)
    {
        builder.Property(r => r.ContainerId)
            .HasConversion(ContainerIdConverter)
            .HasMaxLength(ContainerIdMaxLength)
            .IsUnicode(false)
            .IsRequired()
            .HasColumnName("container_id");

        builder.Property(r => r.StartedAt)
            .HasColumnName(WorkerRunValueConverters.StartedAtColumn);

        builder.Property(r => r.BranchName)
            .HasConversion(WorkerRunValueConverters.BranchNameConverter)
            .HasMaxLength(WorkerRunValueConverters.BranchNameMaxLength)
            .IsUnicode(false)
            .HasColumnName("branch_name");

        builder.Property(r => r.MonitoredRepositoryId)
            .HasConversion(WorkerRunValueConverters.MonitoredRepositoryIdConverter)
            .HasColumnName("monitored_repository_id");

        builder.Property(r => r.LastActivityAt)
            .HasColumnName("last_activity_at");

        builder.Property(r => r.CancelRequestedAt)
            .HasColumnName(WorkerRunValueConverters.CancelRequestedAtColumn);
    }
}

public sealed class CompletedRunConfiguration : IEntityTypeConfiguration<CompletedRun>
{
    private const int PullRequestUrlMaxLength = 2000;

    private static readonly ValueConverter<PullRequestUrl, string> PullRequestUrlConverter = new(
        url => url.Value,
        value => PullRequestUrl.From(value));

    public void Configure(EntityTypeBuilder<CompletedRun> builder)
    {
        builder.Property(r => r.ExitCode)
            .HasColumnName("exit_code");

        builder.Property(r => r.CompletedAt)
            .HasColumnName("completed_at");

        builder.Property(r => r.BranchName)
            .HasConversion(WorkerRunValueConverters.BranchNameConverter)
            .HasMaxLength(WorkerRunValueConverters.BranchNameMaxLength)
            .IsUnicode(false)
            .HasColumnName("branch_name");

        builder.Property(r => r.PullRequestUrl)
            .HasConversion(PullRequestUrlConverter)
            .HasMaxLength(PullRequestUrlMaxLength)
            .IsUnicode(false)
            .HasColumnName("pull_request_url");

        builder.Property(r => r.ContainerOutput)
            .HasMaxLength(int.MaxValue)
            .IsUnicode(true)
            .HasColumnType("TEXT")
            .HasColumnName("container_output");

        builder.Property(r => r.ReviewCommentFailure)
            .HasMaxLength(CompletedRun.ReviewCommentFailureMaxLength)
            .IsUnicode(true)
            .HasColumnName("review_comment_failure");

        builder.Property(r => r.CancelRequestedAt)
            .HasColumnName(WorkerRunValueConverters.CancelRequestedAtColumn);

        builder.Property(r => r.StartedAt)
            .HasColumnName(WorkerRunValueConverters.StartedAtColumn);

        builder.Property(r => r.ExitedAt)
            .HasColumnName(WorkerRunValueConverters.ExitedAtColumn);

        builder.Property(r => r.PublishedAt)
            .HasColumnName(WorkerRunValueConverters.PublishedAtColumn);

        WorkerRunValueConverters.ConfigurePublishedCommitSubjects(builder.Property(r => r.PublishedCommitSubjects));

        builder.Property(r => r.PullRequestSummary)
            .HasMaxLength(WorkerRunValueConverters.PullRequestSummaryMaxLength)
            .HasColumnName(WorkerRunValueConverters.PullRequestSummaryColumn);

        WorkerRunValueConverters.ConfigurePullRequestDescriptionDraft(builder.Property(r => r.PullRequestDescriptionDraft));

        builder.OwnsOne(r => r.ResultSummary, summary =>
        {
            summary.Property(s => s.ResultText)
                .HasMaxLength(RunResultSummary.ResultTextMaxLength)
                .IsUnicode(false)
                .HasColumnName("result_text");

            summary.Property(s => s.Subtype)
                .HasMaxLength(RunResultSummary.SubtypeMaxLength)
                .IsUnicode(false)
                .HasColumnName("subtype");

            summary.Property(s => s.IsError)
                .HasColumnName("is_error");

            summary.Property(s => s.DurationMs)
                .HasColumnName("duration_ms");

            summary.Property(s => s.NumTurns)
                .HasColumnName("num_turns");

            summary.Property(s => s.TotalCostUsd)
                .HasPrecision(18, 6)
                .HasColumnName("total_cost_usd");

            summary.Property(s => s.InputTokens)
                .HasColumnName("input_tokens");

            summary.Property(s => s.CacheReadInputTokens)
                .HasColumnName("cache_read_input_tokens");

            summary.Property(s => s.CacheCreationInputTokens)
                .HasColumnName("cache_creation_input_tokens");

            summary.Property(s => s.OutputTokens)
                .HasColumnName("output_tokens");

            summary.Ignore(s => s.Tokens);
        });
    }
}

public sealed class FailedRunConfiguration : IEntityTypeConfiguration<FailedRun>
{
    private static FailureReason DeserializeReason(string json)
    {
        return JsonSerializer.Deserialize<FailureReason>(json, (JsonSerializerOptions?)null)
            ?? throw new InvalidOperationException($"Failed to deserialize FailureReason from JSON: {json}");
    }

    public void Configure(EntityTypeBuilder<FailedRun> builder)
    {
        ValueConverter<FailureReason, string> reasonConverter = new(
            reason => JsonSerializer.Serialize(reason, (JsonSerializerOptions?)null),
            json => DeserializeReason(json));

        builder.Property(r => r.Reason)
            .HasConversion(reasonConverter)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("reason");

        builder.Property(r => r.FailedAt)
            .HasColumnName("failed_at");

        builder.Property(r => r.BranchName)
            .HasConversion(WorkerRunValueConverters.BranchNameConverter)
            .HasMaxLength(WorkerRunValueConverters.BranchNameMaxLength)
            .IsUnicode(false)
            .HasColumnName("branch_name");

        builder.Property(r => r.ContainerOutput)
            .HasMaxLength(int.MaxValue)
            .IsUnicode(true)
            .HasColumnType("TEXT")
            .HasColumnName("container_output");

        builder.Property(r => r.CancelRequestedAt)
            .HasColumnName(WorkerRunValueConverters.CancelRequestedAtColumn);

        builder.Property(r => r.StartedAt)
            .HasColumnName(WorkerRunValueConverters.StartedAtColumn);

        builder.Property(r => r.ExitedAt)
            .HasColumnName(WorkerRunValueConverters.ExitedAtColumn);

        builder.Property(r => r.PublishedAt)
            .HasColumnName(WorkerRunValueConverters.PublishedAtColumn);

        WorkerRunValueConverters.ConfigurePublishedCommitSubjects(builder.Property(r => r.PublishedCommitSubjects));

        builder.Property(r => r.PullRequestSummary)
            .HasMaxLength(WorkerRunValueConverters.PullRequestSummaryMaxLength)
            .HasColumnName(WorkerRunValueConverters.PullRequestSummaryColumn);

        WorkerRunValueConverters.ConfigurePullRequestDescriptionDraft(builder.Property(r => r.PullRequestDescriptionDraft));

        builder.OwnsOne(r => r.ResultSummary, summary =>
        {
            summary.Property(s => s.ResultText)
                .HasMaxLength(RunResultSummary.ResultTextMaxLength)
                .IsUnicode(false)
                .HasColumnName("result_text");

            summary.Property(s => s.Subtype)
                .HasMaxLength(RunResultSummary.SubtypeMaxLength)
                .IsUnicode(false)
                .HasColumnName("subtype");

            summary.Property(s => s.IsError)
                .HasColumnName("is_error");

            summary.Property(s => s.DurationMs)
                .HasColumnName("duration_ms");

            summary.Property(s => s.NumTurns)
                .HasColumnName("num_turns");

            summary.Property(s => s.TotalCostUsd)
                .HasPrecision(18, 6)
                .HasColumnName("total_cost_usd");

            summary.Property(s => s.InputTokens)
                .HasColumnName("input_tokens");

            summary.Property(s => s.CacheReadInputTokens)
                .HasColumnName("cache_read_input_tokens");

            summary.Property(s => s.CacheCreationInputTokens)
                .HasColumnName("cache_creation_input_tokens");

            summary.Property(s => s.OutputTokens)
                .HasColumnName("output_tokens");

            summary.Ignore(s => s.Tokens);
        });
    }
}

public sealed class UnpublishedRunConfiguration : IEntityTypeConfiguration<UnpublishedRun>
{
    private const int StopReasonMaxLength = 20;

    private static readonly ValueConverter<RunStopReason, string> StopReasonConverter = new(
        reason => ToStored(reason),
        value => FromStored(value));

    public void Configure(EntityTypeBuilder<UnpublishedRun> builder)
    {
        builder.Property(r => r.StartedAt)
            .HasColumnName(WorkerRunValueConverters.StartedAtColumn);

        builder.Property(r => r.BranchName)
            .HasConversion(WorkerRunValueConverters.BranchNameConverter)
            .HasMaxLength(WorkerRunValueConverters.BranchNameMaxLength)
            .IsUnicode(false)
            .HasColumnName("branch_name");

        builder.Property(r => r.MonitoredRepositoryId)
            .HasConversion(WorkerRunValueConverters.MonitoredRepositoryIdConverter)
            .HasColumnName("monitored_repository_id");

        builder.Property(r => r.CancelRequestedAt)
            .HasColumnName(WorkerRunValueConverters.CancelRequestedAtColumn);

        builder.Property(r => r.ExitCode)
            .HasColumnName("exit_status_code");

        builder.Property(r => r.OomKilled)
            .HasColumnName("exit_oom_killed");

        builder.Property(r => r.StopReason)
            .HasConversion(StopReasonConverter)
            .HasMaxLength(StopReasonMaxLength)
            .IsUnicode(false)
            .HasColumnName("stop_reason");

        builder.Property(r => r.ExitedAt)
            .HasColumnName(WorkerRunValueConverters.ExitedAtColumn);

        builder.Property(r => r.ContainerOutput)
            .HasMaxLength(int.MaxValue)
            .IsUnicode(true)
            .HasColumnType("TEXT")
            .HasColumnName("container_output");

        builder.Property(r => r.PullRequestSummary)
            .HasMaxLength(WorkerRunValueConverters.PullRequestSummaryMaxLength)
            .HasColumnName(WorkerRunValueConverters.PullRequestSummaryColumn);

        WorkerRunValueConverters.ConfigurePullRequestDescriptionDraft(builder.Property(r => r.PullRequestDescriptionDraft));

        builder.Property(r => r.ListedScreenshots)
            .HasConversion(ScreenshotValueConverters.ListedConverter, ScreenshotValueConverters.ListedComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .IsRequired()
            .HasDefaultValue(Array.Empty<ListedScreenshot>())
            .HasColumnName("listed_screenshots");

        builder.Property(r => r.FailedPublishAttempts)
            .HasColumnName("failed_publish_attempts");

        WorkerRunValueConverters.ConfigurePublishedCommitSubjects(builder.Property(r => r.PublishedCommitSubjects));

        builder.Property(r => r.PublishedAt)
            .HasColumnName(WorkerRunValueConverters.PublishedAtColumn);

        builder.Property(r => r.PullRequestSettledAt)
            .HasColumnName("pull_request_settled_at");

        builder.Property(r => r.PendingTranscript)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("pending_transcript");

        builder.Property(r => r.PendingTranscriptCapturedAt)
            .HasColumnName("pending_transcript_captured_at");

        builder.Ignore(r => r.Exit);
        builder.Ignore(r => r.DiscardsAt);
        builder.Ignore(r => r.PullRequestText);
    }

    private static string ToStored(RunStopReason reason) => reason switch
    {
        RunStopReason.Exited => "exited",
        RunStopReason.TimedOut => "timed_out",
        RunStopReason.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown stop reason."),
    };

    private static RunStopReason FromStored(string value) => value switch
    {
        "exited" => RunStopReason.Exited,
        "timed_out" => RunStopReason.TimedOut,
        "cancelled" => RunStopReason.Cancelled,
        _ => throw new InvalidOperationException($"Unknown stored stop reason: {value}"),
    };
}

public sealed class PublishingRunConfiguration : IEntityTypeConfiguration<PublishingRun>
{
    public void Configure(EntityTypeBuilder<PublishingRun> builder)
    {
        builder.Ignore(r => r.HasPublished);
    }
}

public sealed class PublishFailedRunConfiguration : IEntityTypeConfiguration<PublishFailedRun>
{
    public void Configure(EntityTypeBuilder<PublishFailedRun> builder)
    {
        builder.Property(r => r.PublishFailureReason)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("publish_failure_reason");

        builder.Property(r => r.PublishFailedAt)
            .HasColumnName("publish_failed_at");

        builder.Property(r => r.NextPublishAttemptAt)
            .HasColumnName("next_publish_attempt_at");

        builder.Property(r => r.PublishHeldBy)
            .HasConversion(HeldByConverter)
            .HasMaxLength(HeldByMaxLength)
            .IsUnicode(false)
            .HasColumnName("publish_held_by");

        builder.Ignore(r => r.IsExhausted);
    }

    private const int HeldByMaxLength = 32;

    private static readonly ValueConverter<PublishHeldBy, string> HeldByConverter = new(
        cause => ToStored(cause),
        value => FromStored(value));

    private static string ToStored(PublishHeldBy cause) => cause switch
    {
        PublishHeldBy.HostPaused => "host_paused",
        PublishHeldBy.TokenUnusable => "token_unusable",
        PublishHeldBy.WriteAccessRefused => "write_access_refused",
        PublishHeldBy.WriteAccessDenied => "write_access_denied",
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "Unknown publish hold cause."),
    };

    private static PublishHeldBy FromStored(string value) => value switch
    {
        "host_paused" => PublishHeldBy.HostPaused,
        "token_unusable" => PublishHeldBy.TokenUnusable,
        "write_access_refused" => PublishHeldBy.WriteAccessRefused,
        "write_access_denied" => PublishHeldBy.WriteAccessDenied,
        _ => throw new InvalidOperationException($"Unknown stored publish hold cause: {value}"),
    };
}

public sealed class PublishBlockedRunConfiguration : IEntityTypeConfiguration<PublishBlockedRun>
{
    public void Configure(EntityTypeBuilder<PublishBlockedRun> builder)
    {
        builder.Property(r => r.SecretFindings)
            .HasConversion(DiffGateValueConverters.SecretFindingsConverter, DiffGateValueConverters.SecretFindingsComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("secret_findings");

        builder.Property(r => r.PublishBlockedAt)
            .HasColumnName("publish_blocked_at");
    }
}

// The Diff gate's facts are stored as JSON through explicit row shapes, so a domain rename never changes stored data and
// a finding row has no field for a matched value.
file static class DiffGateValueConverters
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static readonly ValueConverter<IReadOnlyList<RevertedFile>, string> RevertedFilesConverter = new(
        files => JsonSerializer.Serialize(files.Select(ToRow).ToList(), JsonOptions),
        json => FromRows(JsonSerializer.Deserialize<List<RevertedFileRow>>(json, JsonOptions)));

    internal static readonly ValueComparer<IReadOnlyList<RevertedFile>> RevertedFilesComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        files => files.Aggregate(0, (hash, file) => HashCode.Combine(hash, file)),
        files => files.ToList());

    internal static readonly ValueConverter<IReadOnlyList<SecretFinding>, string> SecretFindingsConverter = new(
        findings => JsonSerializer.Serialize(findings.Select(ToRow).ToList(), JsonOptions),
        json => FromRows(JsonSerializer.Deserialize<List<SecretFindingRow>>(json, JsonOptions)));

    internal static readonly ValueComparer<IReadOnlyList<SecretFinding>> SecretFindingsComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        findings => findings.Aggregate(0, (hash, finding) => HashCode.Combine(hash, finding)),
        findings => findings.ToList());

    private static RevertedFileRow ToRow(RevertedFile file) => new(
        file.Path,
        file.Reason switch
        {
            RevertedFileReason.Oversized => "oversized",
            RevertedFileReason.Binary => "binary",
            _ => throw new ArgumentOutOfRangeException(nameof(file), file.Reason, "Unknown reverted-file reason."),
        },
        file.SizeBytes,
        file.BlobId,
        file.Sha256,
        file.Mode,
        file.RestoredBlobId,
        file.Commit?.Value);

    private static List<RevertedFile> FromRows(List<RevertedFileRow>? rows) =>
        rows?.Select(row => new RevertedFile(
            row.Path,
            row.Reason switch
            {
                "oversized" => RevertedFileReason.Oversized,
                "binary" => RevertedFileReason.Binary,
                _ => throw new InvalidOperationException($"Unknown stored reverted-file reason: {row.Reason}"),
            },
            row.SizeBytes,
            IdentityOf(row))).ToList() ?? [];

    // A row stored before the Publisher reported the identity has none of its fields.
    private static RevertedFileIdentity? IdentityOf(RevertedFileRow row) =>
        row.BlobId is null
            ? null
            : new RevertedFileIdentity(
                row.BlobId,
                row.Sha256 ?? throw new InvalidOperationException("A stored reverted file with a blob id has no sha256."),
                row.Mode ?? throw new InvalidOperationException("A stored reverted file with a blob id has no mode."),
                row.RestoredBlobId,
                CommitSha.From(row.Commit ?? throw new InvalidOperationException("A stored reverted file with a blob id has no commit.")));

    private static SecretFindingRow ToRow(SecretFinding finding) =>
        new(finding.Path, finding.Line, finding.Commit.Value, finding.RuleId);

    private static List<SecretFinding> FromRows(List<SecretFindingRow>? rows) =>
        rows?.Select(row => new SecretFinding(row.Path, row.Line, CommitSha.From(row.Commit), row.RuleId)).ToList() ?? [];

    private sealed record RevertedFileRow(
        string Path,
        string Reason,
        long SizeBytes,
        string? BlobId = null,
        string? Sha256 = null,
        string? Mode = null,
        string? RestoredBlobId = null,
        string? Commit = null);

    private sealed record SecretFindingRow(string Path, int Line, string Commit, string RuleId);
}

// The screenshot facts (ADR 0136) are stored as JSON through explicit row shapes, so a domain rename never changes
// stored data. Each stored value passed its value object's rules when it was written.
file static class ScreenshotValueConverters
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static readonly ValueConverter<IReadOnlyList<ListedScreenshot>, string> ListedConverter = new(
        listed => JsonSerializer.Serialize(listed.Select(ToRow).ToList(), JsonOptions),
        json => FromRows(JsonSerializer.Deserialize<List<ListedScreenshotRow>>(json, JsonOptions)));

    internal static readonly ValueComparer<IReadOnlyList<ListedScreenshot>> ListedComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        listed => listed.Aggregate(0, (hash, entry) => HashCode.Combine(hash, entry)),
        listed => listed.ToList());

    internal static readonly ValueConverter<IReadOnlyList<Screenshot>, string> SetConverter = new(
        set => JsonSerializer.Serialize(set.Select(ToRow).ToList(), JsonOptions),
        json => FromRows(JsonSerializer.Deserialize<List<ScreenshotRow>>(json, JsonOptions)));

    internal static readonly ValueComparer<IReadOnlyList<Screenshot>> SetComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        set => set.Aggregate(0, (hash, entry) => HashCode.Combine(hash, entry)),
        set => set.ToList());

    private static ListedScreenshotRow ToRow(ListedScreenshot entry) => new(entry.File.Value, entry.Caption.Value);

    private static List<ListedScreenshot> FromRows(List<ListedScreenshotRow>? rows) =>
        rows?.Select(row => new ListedScreenshot(File(row.File), Caption(row.Caption))).ToList() ?? [];

    private static ScreenshotRow ToRow(Screenshot entry) => entry switch
    {
        Screenshot.Attached attached => new(attached.File.Value, attached.Caption.Value, attached.Url.Value, Error: null),
        Screenshot.NotAttached notAttached => new(notAttached.File.Value, notAttached.Caption.Value, Url: null, ToStored(notAttached.Error)),
        _ => throw new ArgumentOutOfRangeException(nameof(entry), entry, "Unknown screenshot entry."),
    };

    private static List<Screenshot> FromRows(List<ScreenshotRow>? rows) =>
        rows?.Select(row => row.Url is { } url
            ? (Screenshot)new Screenshot.Attached(File(row.File), Caption(row.Caption), ScreenshotUrl.TryCreate(url)
                ?? throw new InvalidOperationException($"Stored screenshot URL is not valid: {url}"))
            : new Screenshot.NotAttached(File(row.File), Caption(row.Caption), FromStored(row.Error))).ToList() ?? [];

    private static ScreenshotFile File(string value) =>
        ScreenshotFile.TryCreate(value) ?? throw new InvalidOperationException($"Stored screenshot name is not valid: {value}");

    private static ScreenshotCaption Caption(string value) =>
        ScreenshotCaption.TryCreate(value) ?? throw new InvalidOperationException("Stored screenshot caption is not valid.");

    private static string ToStored(ScreenshotUploadError error) => error switch
    {
        ScreenshotUploadError.Invalid => "invalid",
        ScreenshotUploadError.TooLarge => "too_large",
        ScreenshotUploadError.UnsupportedHost => "unsupported_host",
        ScreenshotUploadError.Forbidden => "forbidden",
        ScreenshotUploadError.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, "Unknown screenshot upload error."),
    };

    private static ScreenshotUploadError FromStored(string? value) => value switch
    {
        "invalid" => ScreenshotUploadError.Invalid,
        "too_large" => ScreenshotUploadError.TooLarge,
        "unsupported_host" => ScreenshotUploadError.UnsupportedHost,
        "forbidden" => ScreenshotUploadError.Forbidden,
        "failed" => ScreenshotUploadError.Failed,
        _ => throw new InvalidOperationException($"Unknown stored screenshot upload error: {value}"),
    };

    private sealed record ListedScreenshotRow(string File, string Caption);

    private sealed record ScreenshotRow(string File, string Caption, string? Url, string? Error);
}
