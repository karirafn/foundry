using Foundry.Modules.Workers.Domain.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

public sealed class PendingRetrospectiveConfiguration : IEntityTypeConfiguration<PendingRetrospective>
{
    public void Configure(EntityTypeBuilder<PendingRetrospective> builder)
    {
        builder.ToTable("pending_retrospectives");

        builder.HasKey(p => p.AuditId);

        builder.Property(p => p.AuditId)
            .HasColumnName("audit_id");

        builder.Property(p => p.RequestedAt)
            .HasColumnName("requested_at");
    }
}
