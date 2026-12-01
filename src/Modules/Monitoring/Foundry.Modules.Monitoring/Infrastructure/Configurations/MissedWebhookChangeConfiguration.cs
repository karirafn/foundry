using System.Globalization;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Monitoring.Infrastructure.Configurations;

internal sealed class MissedWebhookChangeConfiguration : IEntityTypeConfiguration<MissedWebhookChange>
{
    public void Configure(EntityTypeBuilder<MissedWebhookChange> builder)
    {
        builder.ToTable("missed_webhook_changes");

        builder.HasKey(c => c.Id);

        builder.Property(c => c.Id)
            .ValueGeneratedNever()
            .HasColumnName("id");

        builder.Property(c => c.MonitoredRepositoryId)
            .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
            .HasColumnName("monitored_repository_id");

        builder.Property(c => c.Categories)
            .HasConversion<int>()
            .HasColumnName("categories");

        // Stored as ISO 8601 TEXT so the window and retention cutoff comparisons translate to SQL.
        builder.Property(c => c.DetectedAt)
            .IsRequired()
            .HasConversion(
                dto => dto.UtcDateTime.ToString("O"),
                s => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
            .HasColumnType("TEXT")
            .HasColumnName("detected_at");

        builder.HasIndex(c => c.DetectedAt);

        builder.HasOne<MonitoredRepository>()
            .WithMany()
            .HasForeignKey(c => c.MonitoredRepositoryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
