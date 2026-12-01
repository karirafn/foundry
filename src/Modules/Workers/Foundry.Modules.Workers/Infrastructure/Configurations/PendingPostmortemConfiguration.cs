using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

public sealed class PendingPostmortemConfiguration : IEntityTypeConfiguration<PendingPostmortem>
{
    public void Configure(EntityTypeBuilder<PendingPostmortem> builder)
    {
        builder.ToTable("pending_postmortems");

        builder.HasKey(p => p.TransitionId);

        builder.Property(p => p.TransitionId)
            .HasColumnName("transition_id");

        builder.Property(p => p.IssueId)
            .HasConversion(new StronglyTypedIdValueConverter<IssueId>())
            .HasColumnName("issue_id");

        builder.Property(p => p.RequestedAt)
            .HasColumnName("requested_at");

        builder.HasIndex(p => p.RequestedAt);
    }
}
