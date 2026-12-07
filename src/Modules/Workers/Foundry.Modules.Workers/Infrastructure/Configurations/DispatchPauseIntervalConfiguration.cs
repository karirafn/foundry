using System.Globalization;

using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

public sealed class DispatchPauseIntervalConfiguration : IEntityTypeConfiguration<DispatchPauseInterval>
{
    internal const string DispatchPauseIdProperty = "DispatchPauseId";

    private const int ReasonMaxLength = 20;
    private const int HostMaxLength = 253;

    public void Configure(EntityTypeBuilder<DispatchPauseInterval> builder)
    {
        builder.ToTable("dispatch_pause_intervals");

        builder.HasKey(i => i.Id);

        builder.Property(i => i.Id)
            .HasConversion(new StronglyTypedIdValueConverter<DispatchPauseIntervalId>())
            .ValueGeneratedNever()
            .HasColumnName("id");

        builder.Property<DispatchPauseId>(DispatchPauseIdProperty)
            .HasConversion(new StronglyTypedIdValueConverter<DispatchPauseId>())
            .HasColumnName("dispatch_pause_id");

        builder.Property(i => i.Reason)
            .HasConversion(new ValueConverter<DispatchPauseReason, string>(
                reason => DispatchPauseReasonTokens.ToToken(reason),
                token => DispatchPauseReasonTokens.FromToken(token)))
            .HasMaxLength(ReasonMaxLength)
            .IsUnicode(false)
            .IsRequired()
            .HasColumnName("reason");

        builder.Property(i => i.Host)
            .HasMaxLength(HostMaxLength)
            .HasColumnName("host");

        // Stored as ISO 8601 TEXT so time comparisons, such as the retention sweep's cutoff, translate to SQL.
        ValueConverter<DateTimeOffset, string> isoInstant = new(
            dto => dto.UtcDateTime.ToString("O"),
            s => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

        builder.Property(i => i.StartedAt)
            .HasConversion(isoInstant)
            .HasColumnType("TEXT")
            .HasColumnName("started_at");

        builder.Property(i => i.EndedAt)
            .HasConversion(isoInstant)
            .HasColumnType("TEXT")
            .HasColumnName("ended_at");

        builder.Ignore(i => i.IsOpen);

        builder.HasIndex(i => i.EndedAt)
            .HasDatabaseName("ix_dispatch_pause_intervals_ended_at");
    }
}
