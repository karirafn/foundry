using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

public sealed class PendingVettingConfiguration : IEntityTypeConfiguration<PendingVetting>
{
    public void Configure(EntityTypeBuilder<PendingVetting> builder)
    {
        builder.ToTable("pending_vettings");

        builder.HasKey(p => new { p.SuggestionId, p.Round });

        builder.Property(p => p.SuggestionId)
            .HasColumnName("suggestion_id");

        builder.Property(p => p.Round)
            .HasColumnName("round");

        builder.Property(p => p.VettingId)
            .HasColumnName("vetting_id");

        builder.Property(p => p.RequestedAt)
            .HasColumnName("requested_at");

        builder.Property(p => p.WorkerRunId)
            .HasConversion(new StronglyTypedIdValueConverter<WorkerRunId>())
            .HasColumnName("worker_run_id");

        builder.HasIndex(p => p.WorkerRunId);
    }
}
