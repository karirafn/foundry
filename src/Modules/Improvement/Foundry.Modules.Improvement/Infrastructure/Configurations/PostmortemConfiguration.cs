using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal sealed class PostmortemConfiguration : IEntityTypeConfiguration<Postmortem>
{
    public void Configure(EntityTypeBuilder<Postmortem> builder)
    {
        builder.ToTable("postmortems");

        builder.HasKey(p => p.Id);

        builder.Property(p => p.Id)
            .HasConversion(new StronglyTypedIdValueConverter<PostmortemId>())
            .ValueGeneratedNever()
            .HasColumnName("id");

        builder.Ignore(p => p.HasEnded);
        builder.Ignore(p => p.DomainEvents);
        builder.Ignore(p => p.IntegrationEvents);

        builder.Property(p => p.IssueId)
            .HasColumnName("issue_id");

        builder.Property(p => p.TransitionId)
            .HasColumnName("transition_id");

        builder.Property(p => p.FinishedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("finished_at");

        builder.Property(p => p.WorkerRunId)
            .HasColumnName("worker_run_id");

        builder.Property(p => p.Status)
            .HasConversion(ImprovementValueConverters.Tokens(PostmortemStatusTokenTable.Table))
            .HasColumnName("status");

        builder.Property(p => p.SkippedReason)
            .HasConversion(ImprovementValueConverters.Tokens(PostmortemSkippedReasonTokenTable.Table))
            .HasColumnName("skipped_reason");

        builder.Property(p => p.FailureCategory)
            .HasColumnName("failure_category");

        // A redelivered IssueFinished carries the same terminal entry, so it can add no second record. Backfilled
        // records have no terminal entry; a unique index treats their NULLs as distinct.
        builder.HasIndex(p => p.TransitionId)
            .IsUnique();

        builder.HasIndex(p => new { p.IssueId, p.FinishedAt });

        builder.HasIndex(p => p.WorkerRunId);
    }
}
