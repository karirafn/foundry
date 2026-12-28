using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

internal sealed class ReviewConflictCheckConfiguration : IEntityTypeConfiguration<ReviewConflictCheck>
{
    public const string TableName = "review_conflict_checks";

    public const string SlotHolderIndexName = "ix_review_conflict_checks_slot_holder";

    public void Configure(EntityTypeBuilder<ReviewConflictCheck> builder)
    {
        builder.ToTable(TableName);

        builder.HasKey(c => new { c.MonitoredRepositoryId, c.IssueNumber });

        builder.Property(c => c.MonitoredRepositoryId)
            .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
            .HasColumnName("monitored_repository_id");

        builder.Property(c => c.IssueNumber)
            .HasColumnName("issue_number");

        builder.Property(c => c.CheckedPullRequestHeadSha)
            .IsRequired()
            .HasColumnName("checked_pull_request_head_sha");

        builder.Property(c => c.CheckedDefaultHeadSha)
            .IsRequired()
            .HasColumnName("checked_default_head_sha");

        builder.Property(c => c.Outcome)
            .HasConversion(o => ReviewConflictOutcomeNames.ToName(o), s => ReviewConflictOutcomeNames.FromName(s))
            .IsRequired()
            .HasColumnName("outcome");

        builder.Property(c => c.HoldsSlot)
            .HasColumnName("holds_slot");

        builder.Property(c => c.CheckedAt)
            .HasColumnName("checked_at");

        // The check and its completion handler each load and save the queue in their own scope, so both can find the
        // slot free; the database lets only the first of them commit a holder.
        builder.HasIndex(c => c.MonitoredRepositoryId)
            .IsUnique()
            .HasFilter("holds_slot = 1")
            .HasDatabaseName(SlotHolderIndexName);

        builder.Ignore(c => c.CheckedPair);

        builder.HasOne<MonitoredRepository>()
            .WithMany()
            .HasForeignKey(c => c.MonitoredRepositoryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
