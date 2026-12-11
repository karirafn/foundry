using System.Globalization;

using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

public sealed class HostSessionConfiguration : IEntityTypeConfiguration<HostSession>
{
    public void Configure(EntityTypeBuilder<HostSession> builder)
    {
        builder.ToTable("host_sessions");

        builder.HasKey(s => s.Id);

        builder.Property(s => s.Id)
            .HasConversion(new StronglyTypedIdValueConverter<HostSessionId>())
            .ValueGeneratedNever()
            .HasColumnName("id");

        // Stored as ISO 8601 UTC TEXT like the other interval tables, so the text sorts in time order.
        ValueConverter<DateTimeOffset, string> isoInstant = new(
            dto => dto.UtcDateTime.ToString("O"),
            s => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

        builder.Property(s => s.StartedAt)
            .HasConversion(isoInstant)
            .HasColumnType("TEXT")
            .HasColumnName("started_at");

        builder.Property(s => s.LastSeenAt)
            .HasConversion(isoInstant)
            .HasColumnType("TEXT")
            .HasColumnName("last_seen_at");

        builder.HasIndex(s => s.StartedAt)
            .HasDatabaseName("ix_host_sessions_started_at");
    }
}
