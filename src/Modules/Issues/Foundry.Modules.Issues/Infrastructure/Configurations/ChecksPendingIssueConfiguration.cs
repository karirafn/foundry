using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Issues.Infrastructure.Configurations;

public sealed class ChecksPendingIssueConfiguration : IEntityTypeConfiguration<ChecksPendingIssue>
{
    public void Configure(EntityTypeBuilder<ChecksPendingIssue> builder)
    {
        builder.Property(i => i.WorkerRunId)
            .HasConversion(new StronglyTypedIdValueConverter<WorkerRunId>())
            .HasColumnName("worker_run_id");

        builder.Property(i => i.BranchName)
            .HasMaxLength(IssueColumnLimits.BranchNameMaxLength)
            .IsUnicode(false)
            .HasColumnName("branch_name");

        builder.Property(i => i.PullRequestUrl)
            .HasMaxLength(IssueColumnLimits.PullRequestUrlMaxLength)
            .IsUnicode(false)
            .HasColumnName("pull_request_url");

        builder.Property(i => i.EnteredChecksPendingAt)
            .HasColumnName("entered_checks_pending_at");

        builder.Property(i => i.FeedbackCutoffAt)
            .HasColumnName("feedback_cutoff_at");

        builder.Property(i => i.RebaseOutcome)
            .HasConversion(RebaseOutcomeJsonConversion.Converter, RebaseOutcomeJsonConversion.Comparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("rebase_outcome");

        builder.Property(i => i.Reason)
            .HasConversion(ChecksPendingReasonJsonConversion.Converter, ChecksPendingReasonJsonConversion.Comparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("checks_pending_reason");

        builder.Property(i => i.RebaseConflictAttempts)
            .HasDefaultValue(0)
            .HasColumnName("rebase_conflict_attempts");

        builder.Property(i => i.OwedChecksRetryHeadSha)
            .HasMaxLength(IssueColumnLimits.HeadShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("owed_checks_retry_head_sha");

        builder.Property(i => i.ChecksRetriedAt)
            .HasColumnName("checks_retried_at");

        builder.Property(i => i.InfrastructureChecksRetryHeadSha)
            .HasMaxLength(IssueColumnLimits.HeadShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("infrastructure_checks_retry_head_sha");

        builder.Property(i => i.FixChecksRetryHeadSha)
            .HasMaxLength(IssueColumnLimits.HeadShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("fix_checks_retry_head_sha");
    }
}
