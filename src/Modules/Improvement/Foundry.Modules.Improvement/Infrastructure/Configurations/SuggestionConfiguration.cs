using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal sealed class SuggestionConfiguration : IEntityTypeConfiguration<Suggestion>
{
    private const string SuggestionIdColumn = "suggestion_id";

    private static readonly ValueConverter<CommitSha, string> CommitShaConverter = new(
        sha => sha.Value,
        value => CommitSha.From(value));

    public void Configure(EntityTypeBuilder<Suggestion> builder)
    {
        builder.ToTable("suggestions");

        builder.HasKey(s => s.Id);

        builder.Property(s => s.Id)
            .HasConversion(new StronglyTypedIdValueConverter<SuggestionId>())
            .ValueGeneratedNever()
            .HasColumnName("id");

        builder.Ignore(s => s.Target);
        builder.Ignore(s => s.SightingCount);
        builder.Ignore(s => s.DomainEvents);
        builder.Ignore(s => s.IntegrationEvents);

        builder.Property(s => s.TargetRepositoryId)
            .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
            .HasColumnName("target_repository_id");

        builder.Property(s => s.Title)
            .HasConversion(ImprovementValueConverters.Text)
            .HasColumnName("title");

        builder.Property(s => s.Summary)
            .HasConversion(ImprovementValueConverters.Text)
            .HasColumnName("summary");

        builder.Property(s => s.Change)
            .HasConversion(ImprovementValueConverters.Text)
            .HasColumnName("change");

        builder.Property(s => s.AcceptanceCriteria)
            .HasConversion(ImprovementValueConverters.AcceptanceCriteria, ImprovementValueConverters.AcceptanceCriteriaComparer)
            .HasColumnName("acceptance_criteria");

        builder.Property(s => s.Type)
            .HasConversion(ImprovementValueConverters.Tokens(SuggestionTypeTokens.Table))
            .HasColumnName("type");

        builder.Property(s => s.Benefit)
            .HasConversion(ImprovementValueConverters.BenefitValue)
            .HasColumnName("benefit");

        builder.Property(s => s.Effort)
            .HasConversion(ImprovementValueConverters.Tokens(EffortTokens.Table))
            .HasColumnName("effort");

        builder.Property(s => s.Confidence)
            .HasConversion(ImprovementValueConverters.Tokens(ConfidenceTokens.Table))
            .HasColumnName("confidence");

        builder.Property(s => s.Files)
            .HasConversion(ImprovementValueConverters.Strings, ImprovementValueConverters.StringsComparer)
            .HasColumnType("TEXT")
            // Suggestions stored before files existed name none.
            .HasDefaultValueSql("'[]'")
            .HasColumnName("files");

        builder.Property(s => s.RevertOf)
            .HasConversion(new StronglyTypedIdValueConverter<SuggestionId>())
            .HasColumnName("revert_of");

        builder.Property(s => s.State)
            .HasConversion(ImprovementValueConverters.Tokens(SuggestionStateTokens.Table))
            .HasColumnName("state");

        builder.Property(s => s.StateChangedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("state_changed_at");

        builder.Property(s => s.ReRaised)
            .HasColumnName("re_raised");

        builder.Property(s => s.UncitedRetrospectiveVerdicts)
            .HasColumnName("uncited_retrospective_verdicts");

        builder.Property(s => s.CreatedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("created_at");

        builder.Property(s => s.FiledIssueNumber)
            .HasColumnName("filed_issue_number");

        builder.Property(s => s.FiledIssueUrl)
            .HasColumnName("filed_issue_url");

        builder.Property(s => s.FilingStatus)
            .HasConversion(ImprovementValueConverters.Tokens(FilingStatusTokens.Table))
            .HasColumnName("filing_status");

        builder.Property(s => s.FilingFailureReason)
            .HasColumnName("filing_failure_reason");

        builder.Property(s => s.FilingRequestedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("filing_requested_at");

        builder.Property(s => s.FilingRepositoryId)
            .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
            .HasColumnName("filing_repository_id");

        builder.Property(s => s.MergedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("merged_at");

        builder.Property(s => s.MergedPullRequestUrl)
            .HasColumnName("merged_pull_request_url");

        builder.Property(s => s.MergeCommit)
            .HasConversion(CommitShaConverter)
            .HasMaxLength(64)
            .IsUnicode(false)
            .HasColumnName("merge_commit");

        builder.Property(s => s.AfterWindowStart)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("after_window_start");

        builder.Property(s => s.AfterWindowEnd)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("after_window_end");

        builder.Property(s => s.Outcome)
            .HasConversion(ImprovementValueConverters.Tokens(MeasurementOutcomeTokens.Table))
            .HasColumnName("outcome");

        builder.Ignore(s => s.CitedEntries);
        builder.Ignore(s => s.Round);
        builder.Ignore(s => s.UpheldByVetting);

        builder.Property(s => s.CurrentVettingId)
            .HasColumnName("current_vetting_id");

        builder.Property(s => s.VettingAttempts)
            .HasDefaultValue(0)
            .HasColumnName("vetting_attempts");

        builder.Property(s => s.VettingFailureReason)
            .HasColumnName("vetting_failure_reason");

        builder.HasIndex(s => s.State);

        builder.HasIndex(s => new { s.FilingRepositoryId, s.FiledIssueNumber });

        builder.OwnsMany(s => s.Sightings, sighting =>
        {
            sighting.ToTable("suggestion_sightings");
            sighting.WithOwner().HasForeignKey(SuggestionIdColumn);
            sighting.HasKey(s => s.Id);

            sighting.Property(s => s.Id)
                .ValueGeneratedNever()
                .HasColumnName("id");

            sighting.Property<SuggestionId>(SuggestionIdColumn)
                .HasConversion(new StronglyTypedIdValueConverter<SuggestionId>())
                .HasColumnName(SuggestionIdColumn);

            sighting.Ignore(s => s.RunIds);

            sighting.Property(s => s.Role)
                .HasConversion(ImprovementValueConverters.Tokens(ImprovementRoleTokens.Table))
                .HasColumnName("role");

            sighting.Property(s => s.WorkerRunId)
                .HasColumnName("worker_run_id");

            sighting.Property(s => s.RecordedAt)
                .HasConversion(ImprovementValueConverters.Timestamp)
                .HasColumnType("TEXT")
                .HasColumnName("recorded_at");

            sighting.Property(s => s.Counted)
                .HasColumnName("counted");

            sighting.Property(s => s.Evidence)
                .HasConversion(ImprovementValueConverters.Evidence, ImprovementValueConverters.EvidenceComparer)
                .HasColumnName("evidence");

            sighting.Property(s => s.ReRaiseReason)
                .HasColumnName("re_raise_reason");

            sighting.HasIndex(s => s.WorkerRunId);
        });

        builder.OwnsMany(s => s.MeasuredEntries, entry =>
        {
            entry.ToTable("suggestion_measured_entries");
            entry.WithOwner().HasForeignKey(SuggestionIdColumn);
            entry.HasKey(e => e.Id);

            entry.Property(e => e.Id)
                .ValueGeneratedNever()
                .HasColumnName("id");

            entry.Property<SuggestionId>(SuggestionIdColumn)
                .HasConversion(new StronglyTypedIdValueConverter<SuggestionId>())
                .HasColumnName(SuggestionIdColumn);

            entry.Ignore(e => e.Before);
            entry.Ignore(e => e.After);
            entry.Ignore(e => e.Improved);

            entry.Property(e => e.EntryId)
                .HasColumnName("entry_id");

            entry.Property(e => e.Definition)
                .HasColumnName("definition");

            entry.Property(e => e.Direction)
                .HasConversion(ImprovementValueConverters.Tokens(MetricDirectionTokens.Table))
                .HasColumnName("direction");

            entry.Property(e => e.Decides)
                .HasColumnName("decides");

            entry.Property(e => e.BeforeValue)
                .HasColumnName("before_value");

            entry.Property(e => e.BeforeDenominator)
                .HasColumnName("before_denominator");

            entry.Property(e => e.AfterValue)
                .HasColumnName("after_value");

            entry.Property(e => e.AfterDenominator)
                .HasColumnName("after_denominator");
        });

        builder.OwnsMany(s => s.Versions, version =>
        {
            version.ToTable("suggestion_versions");
            version.WithOwner().HasForeignKey(SuggestionIdColumn);
            version.HasKey(v => v.Id);

            version.Property(v => v.Id)
                .ValueGeneratedNever()
                .HasColumnName("id");

            version.Property<SuggestionId>(SuggestionIdColumn)
                .HasConversion(new StronglyTypedIdValueConverter<SuggestionId>())
                .HasColumnName(SuggestionIdColumn);

            version.Property(v => v.Round)
                .HasColumnName("round");

            version.Property(v => v.Title)
                .HasConversion(ImprovementValueConverters.Text)
                .HasColumnName("title");

            version.Property(v => v.Summary)
                .HasConversion(ImprovementValueConverters.Text)
                .HasColumnName("summary");

            version.Property(v => v.Change)
                .HasConversion(ImprovementValueConverters.Text)
                .HasColumnName("change");

            version.Property(v => v.AcceptanceCriteria)
                .HasConversion(ImprovementValueConverters.AcceptanceCriteria, ImprovementValueConverters.AcceptanceCriteriaComparer)
                .HasColumnName("acceptance_criteria");

            version.Property(v => v.TargetRepositoryId)
                .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
                .HasColumnName("target_repository_id");

            version.Property(v => v.VetterReason)
                .HasColumnName("vetter_reason");

            version.Property(v => v.VettingRunId)
                .HasColumnName("vetting_run_id");

            version.Property(v => v.CreatedAt)
                .HasConversion(ImprovementValueConverters.Timestamp)
                .HasColumnType("TEXT")
                .HasColumnName("created_at");

            version.HasIndex(SuggestionIdColumn, nameof(SuggestionVersion.Round)).IsUnique();
        });

        builder.OwnsMany(s => s.StateHistory, change =>
        {
            change.ToTable("suggestion_state_changes");
            change.WithOwner().HasForeignKey(SuggestionIdColumn);
            change.HasKey(c => c.Id);

            change.Property(c => c.Id)
                .ValueGeneratedNever()
                .HasColumnName("id");

            change.Property<SuggestionId>(SuggestionIdColumn)
                .HasConversion(new StronglyTypedIdValueConverter<SuggestionId>())
                .HasColumnName(SuggestionIdColumn);

            change.Property(c => c.From)
                .HasConversion(ImprovementValueConverters.Tokens(SuggestionStateTokens.Table))
                .HasColumnName("from_state");

            change.Property(c => c.To)
                .HasConversion(ImprovementValueConverters.Tokens(SuggestionStateTokens.Table))
                .HasColumnName("to_state");

            change.Property(c => c.ChangedAt)
                .HasConversion(ImprovementValueConverters.Timestamp)
                .HasColumnType("TEXT")
                .HasColumnName("changed_at");

            change.Property(c => c.Reason)
                .HasColumnName("reason");

            change.Property(c => c.WorkerRunId)
                .HasColumnName("worker_run_id");

            change.HasIndex(c => c.WorkerRunId);
        });
    }
}
