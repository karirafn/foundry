using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.Snapshots;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal sealed class MetricObservationConfiguration : IEntityTypeConfiguration<MetricObservation>
{
    public void Configure(EntityTypeBuilder<MetricObservation> builder)
    {
        builder.ToTable("metric_observations");

        builder.HasKey(o => new { o.EntryId, o.ObservedAt });

        builder.Property(o => o.EntryId)
            .HasColumnName("entry_id");

        builder.Property(o => o.ObservedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("observed_at");

        builder.Property(o => o.Key)
            .HasColumnName("key");

        builder.Property(o => o.Value)
            .HasColumnName("value");

        builder.Property(o => o.Denominator)
            .HasColumnName("denominator");

        builder.Property(o => o.UnknownCount)
            .HasColumnName("unknown_count");

        builder.Property(o => o.NoData)
            .HasColumnName("no_data");

        builder.Property(o => o.Direction)
            .HasConversion(ImprovementValueConverters.Tokens(MetricDirectionTokens.Table))
            .HasColumnName("direction");

        builder.Property(o => o.Definition)
            .HasColumnName("definition");

        builder.HasIndex(o => o.ObservedAt);
    }
}
