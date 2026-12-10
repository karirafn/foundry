using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal sealed class AuditConfiguration : IEntityTypeConfiguration<Audit>
{
    internal const string RunningIndexName = "ix_audits_running";

    private const string RunningColumn = "running";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static readonly ValueConverter<AuditInput, string> InputConverter = new(
        input => JsonSerializer.Serialize(input, JsonOptions),
        json => JsonSerializer.Deserialize<AuditInput>(json, JsonOptions)!);

    // The input is written once when the audit opens; comparing its JSON is enough to detect a change.
    private static readonly ValueComparer<AuditInput> InputComparer = new(
        (left, right) => JsonSerializer.Serialize(left, JsonOptions) == JsonSerializer.Serialize(right, JsonOptions),
        input => JsonSerializer.Serialize(input, JsonOptions).GetHashCode(StringComparison.Ordinal),
        input => input);

    private static readonly ValueConverter<IReadOnlyList<AuditFriction>, string> FrictionConverter = new(
        friction => JsonSerializer.Serialize(friction, JsonOptions),
        json => string.IsNullOrEmpty(json)
            ? new List<AuditFriction>()
            : JsonSerializer.Deserialize<List<AuditFriction>>(json, JsonOptions) ?? new List<AuditFriction>());

    private static readonly ValueComparer<IReadOnlyList<AuditFriction>> FrictionComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        friction => friction.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
        friction => friction.ToList());

    public void Configure(EntityTypeBuilder<Audit> builder)
    {
        builder.ToTable("audits");

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Id)
            .HasConversion(new StronglyTypedIdValueConverter<AuditId>())
            .ValueGeneratedNever()
            .HasColumnName("id");

        builder.Ignore(a => a.IsRunning);
        builder.Ignore(a => a.DomainEvents);
        builder.Ignore(a => a.IntegrationEvents);

        builder.Property(a => a.WorkerRunId)
            .HasColumnName("worker_run_id");

        builder.Property(a => a.StartedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("started_at");

        builder.Property(a => a.EndedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("ended_at");

        builder.Property(a => a.Commit)
            .HasColumnName("commit");

        builder.Property(a => a.SourceUnavailableReason)
            .HasColumnName("source_unavailable_reason");

        builder.Property(a => a.PacketId)
            .HasConversion(new StronglyTypedIdValueConverter<MetricsPacketId>())
            .HasColumnName("packet_id");

        builder.Property(a => a.Status)
            .HasConversion(ImprovementValueConverters.Tokens(AuditStatusTokens.Table))
            .HasColumnName("status");

        builder.Property(a => a.ClaimedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("claimed_at");

        builder.Property(a => a.RunStartedAt)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("run_started_at");

        builder.Property(a => a.FailureCategory)
            .HasColumnName("failure_category");

        builder.Property(a => a.FailureReason)
            .HasColumnName("failure_reason");

        builder.Property(a => a.Summary)
            .HasMaxLength(Audit.SummaryMaxLength)
            .HasColumnName("summary");

        builder.Property(a => a.Friction)
            .HasConversion(FrictionConverter, FrictionComparer)
            .HasColumnType("TEXT")
            .HasDefaultValueSql("'[]'")
            .HasColumnName("friction");

        builder.Property(a => a.FailedDuring)
            .HasConversion(ImprovementValueConverters.Tokens(AuditStatusTokens.Table))
            .HasColumnName("failed_during");

        builder.ComplexProperty(a => a.Counts, counts =>
        {
            counts.Property(c => c.New).HasColumnName("count_new");
            counts.Property(c => c.Resighted).HasColumnName("count_resighted");
            counts.Property(c => c.Withdrawn).HasColumnName("count_withdrawn");
            counts.Property(c => c.Reverts).HasColumnName("count_reverts");
            counts.Property(c => c.Dropped).HasColumnName("count_dropped");
        });

        builder.Property(a => a.Input)
            .HasConversion(InputConverter, InputComparer)
            .HasColumnType("TEXT")
            .HasColumnName("input");

        // A unique index treats NULLs as distinct, so ended_at itself cannot hold the one-running-audit rule: the
        // generated column is 1 for a running audit, and the partial unique index allows one such row.
        builder.Property<int?>(RunningColumn)
            .HasComputedColumnSql("CASE WHEN ended_at IS NULL THEN 1 END")
            .HasColumnName(RunningColumn);

        builder.HasIndex(RunningColumn)
            .IsUnique()
            .HasFilter("ended_at IS NULL")
            .HasDatabaseName(RunningIndexName);

        builder.HasIndex(a => a.StartedAt);
    }
}
