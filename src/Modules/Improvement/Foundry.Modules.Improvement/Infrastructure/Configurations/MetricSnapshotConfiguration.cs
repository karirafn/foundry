using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.Snapshots;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal sealed class MetricSnapshotConfiguration : IEntityTypeConfiguration<MetricSnapshot>
{
    public void Configure(EntityTypeBuilder<MetricSnapshot> builder)
    {
        builder.ToTable("metric_snapshots");

        // One row per entry per bucket, so a bucket filled twice fails instead of doubling its figures.
        builder.HasKey(s => new { s.BucketKind, s.BucketStart, s.EntryId });

        builder.Property(s => s.BucketKind)
            .HasConversion(ImprovementValueConverters.Tokens(BucketKindTokens.Table))
            .HasColumnName("bucket_kind");

        builder.Property(s => s.BucketStart)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("bucket_start");

        builder.Property(s => s.EntryId)
            .HasColumnName("entry_id");

        builder.Property(s => s.Key)
            .HasColumnName("key");

        builder.Property(s => s.RepositoryId)
            .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
            .HasColumnName("repository_id");

        builder.Property(s => s.Value)
            .HasColumnName("value");

        builder.Property(s => s.Denominator)
            .HasColumnName("denominator");

        builder.Property(s => s.UnknownCount)
            .HasColumnName("unknown_count");

        builder.Property(s => s.NoData)
            .HasColumnName("no_data");

        builder.Property(s => s.Direction)
            .HasConversion(ImprovementValueConverters.Tokens(MetricDirectionTokens.Table))
            .HasColumnName("direction");

        builder.Property(s => s.Definition)
            .HasColumnName("definition");

        builder.HasIndex(s => new { s.BucketKind, s.EntryId, s.BucketStart });
    }
}
