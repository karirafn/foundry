using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal sealed class MetricsPacketConfiguration : IEntityTypeConfiguration<MetricsPacket>
{
    private static readonly ValueConverter<IReadOnlyList<MetricEntry>, string> EntriesConverter = new(
        entries => PacketJson.SerializeEntries(entries),
        json => PacketJson.DeserializeEntries(json));

    private static readonly ValueComparer<IReadOnlyList<MetricEntry>> EntriesComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        entries => entries.Aggregate(0, (hash, entry) => HashCode.Combine(hash, entry.Id.Value)),
        entries => entries.ToList());

    private static readonly ValueConverter<IReadOnlyList<TruncatedList>, string> TruncatedListsConverter = new(
        lists => PacketJson.SerializeTruncatedLists(lists),
        json => PacketJson.DeserializeTruncatedLists(json));

    private static readonly ValueComparer<IReadOnlyList<TruncatedList>> TruncatedListsComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        lists => lists.Aggregate(0, (hash, list) => HashCode.Combine(hash, list)),
        lists => lists.ToList());

    public void Configure(EntityTypeBuilder<MetricsPacket> builder)
    {
        builder.ToTable("metrics_packets");

        builder.HasKey(p => p.Id);

        builder.Property(p => p.Id)
            .HasConversion(new StronglyTypedIdValueConverter<MetricsPacketId>())
            .ValueGeneratedNever()
            .HasColumnName("id");

        builder.Ignore(p => p.DomainEvents);
        builder.Ignore(p => p.IntegrationEvents);

        builder.Property(p => p.AuditId)
            .HasColumnName("audit_id");

        builder.Property(p => p.WindowFrom)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("window_from");

        builder.Property(p => p.WindowTo)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("window_to");

        builder.Property(p => p.Entries)
            .HasConversion(EntriesConverter, EntriesComparer)
            .HasColumnName("entries");

        builder.Property(p => p.TruncatedLists)
            .HasConversion(TruncatedListsConverter, TruncatedListsComparer)
            .HasColumnName("truncated_lists");

        builder.Property(p => p.CreatedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("created_at");

        builder.HasIndex(p => p.AuditId);
        builder.HasIndex(p => p.CreatedAt);
    }
}
