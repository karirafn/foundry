using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

public sealed class ChecksRunConfiguration : IEntityTypeConfiguration<ChecksRun>
{
    private const int StatusMaxLength = 20;
    private const int CommitShaMaxLength = 64;
    private const int BranchNameMaxLength = 500;
    private const int SourceTokenHashMaxLength = 64;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<ChecksRun> builder)
    {
        builder.ToTable("checks_runs");

        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id)
            .HasConversion(new StronglyTypedIdValueConverter<ChecksRunId>())
            .HasColumnName("id");

        builder.Property(r => r.RepositoryId)
            .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
            .HasColumnName("monitored_repository_id");

        builder.Property(r => r.IssueNumber)
            .HasColumnName("issue_number");

        builder.Property(r => r.Branch)
            .HasConversion(PendingRestoreValueConverters.BranchNameConverter)
            .HasMaxLength(BranchNameMaxLength)
            .HasColumnName("branch_name");

        builder.Property(r => r.HeadCommit)
            .HasConversion(PendingRestoreValueConverters.CommitShaConverter)
            .HasMaxLength(CommitShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("head_commit");

        builder.Property(r => r.RequestedAt)
            .HasColumnName("requested_at");

        builder.Property(r => r.Status)
            .HasConversion<string>()
            .HasMaxLength(StatusMaxLength)
            .HasColumnName("status");

        builder.Property(r => r.AutomaticRetryAvailable)
            .HasColumnName("automatic_retry_available");

        builder.Property(r => r.StartedAt)
            .HasColumnName("started_at");

        builder.Property(r => r.SourceTokenHash)
            .HasConversion(new ValueConverter<RunSourceTokenHash, string>(
                hash => hash.Value,
                value => RunSourceTokenHash.FromStored(value)))
            .HasMaxLength(SourceTokenHashMaxLength)
            .IsUnicode(false)
            .HasColumnName("source_token_hash");

        builder.Property(r => r.Result)
            .HasConversion(new ValueConverter<ChecksRunResult?, string?>(
                result => result == null ? null : JsonSerializer.Serialize(result, JsonOptions),
                json => json == null ? null : JsonSerializer.Deserialize<ChecksRunResult>(json, JsonOptions)))
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("result");

        builder.Property(r => r.FinishedAt)
            .HasColumnName("finished_at");

        builder.Property(r => r.LogTail)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("log_tail");

        builder.Ignore(r => r.Duration);

        // A repository has one run per commit: a second request for it returns the first, even when two race.
        builder.HasIndex(r => new { r.RepositoryId, r.HeadCommit })
            .IsUnique()
            .HasDatabaseName("ix_checks_runs_repository_commit");

        builder.HasIndex(r => r.Status)
            .HasDatabaseName("ix_checks_runs_status");

        builder.HasIndex(r => r.SourceTokenHash)
            .HasDatabaseName("ix_checks_runs_source_token_hash");
    }
}
