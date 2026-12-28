using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Monitoring.Infrastructure.Configurations;

internal sealed class PendingMarkReadyConfiguration : IEntityTypeConfiguration<PendingMarkReady>
{
    public void Configure(EntityTypeBuilder<PendingMarkReady> builder)
    {
        builder.ToTable("pending_mark_readies");

        builder.HasKey(m => new { m.MonitoredRepositoryId, m.IssueNumber });

        builder.Property(m => m.MonitoredRepositoryId)
            .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
            .HasColumnName("monitored_repository_id");

        builder.Property(m => m.IssueNumber)
            .HasColumnName("issue_number");

        builder.Property(m => m.EnteredMarkReadyPendingAt)
            .HasColumnName("entered_mark_ready_pending_at");

        builder.Property(m => m.TransientFailures)
            .HasColumnName("transient_failures");

        builder.Property(m => m.NextAttemptAt)
            .HasColumnName("next_attempt_at");

        builder.Property(m => m.ResolvedAt)
            .HasColumnName("resolved_at");

        builder.Ignore(m => m.IsResolved);

        builder.HasOne<MonitoredRepository>()
            .WithMany()
            .HasForeignKey(m => m.MonitoredRepositoryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
