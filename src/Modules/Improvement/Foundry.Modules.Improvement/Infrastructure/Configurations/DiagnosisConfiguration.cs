using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal sealed class DiagnosisConfiguration : IEntityTypeConfiguration<Diagnosis>
{
    public void Configure(EntityTypeBuilder<Diagnosis> builder)
    {
        builder.ToTable("diagnoses");

        builder.HasKey(d => d.Id);

        builder.Property(d => d.Id)
            .ValueGeneratedNever()
            .HasColumnName("id");

        builder.Property(d => d.IssueId)
            .HasColumnName("issue_id");

        builder.Property(d => d.WorkerRunId)
            .HasColumnName("worker_run_id");

        builder.Property(d => d.Category)
            .HasConversion(ImprovementValueConverters.Tokens(DiagnosisCategoryTokens.Table))
            .HasColumnName("category");

        builder.Property(d => d.Summary)
            .HasMaxLength(Diagnosis.SummaryMaxLength)
            .HasColumnName("summary");

        builder.Property(d => d.Evidence)
            .HasConversion(ImprovementValueConverters.Evidence, ImprovementValueConverters.EvidenceComparer)
            .HasColumnType("TEXT")
            .HasColumnName("evidence");

        builder.Property(d => d.Friction)
            .HasConversion(
                new ValueConverter<IReadOnlyList<string>, string>(
                    friction => JsonSerializer.Serialize(friction, JsonSerializerOptions.Default),
                    json => JsonSerializer.Deserialize<List<string>>(json, JsonSerializerOptions.Default) ?? new List<string>()),
                new ValueComparer<IReadOnlyList<string>>(
                    (left, right) => left!.SequenceEqual(right!),
                    friction => friction.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
                    friction => friction.ToList()))
            .HasColumnType("TEXT")
            .HasColumnName("friction");

        builder.Property(d => d.DiagnosedAt)
            .HasColumnName("diagnosed_at");

        // One diagnosis per postmortem run, so a redelivered completion stores nothing twice.
        builder.HasIndex(d => d.WorkerRunId).IsUnique();
        builder.HasIndex(d => d.IssueId);
    }
}
