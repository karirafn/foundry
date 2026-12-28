using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

public sealed class PendingRestoreConfiguration : IEntityTypeConfiguration<PendingRestore>
{
    internal const string PendingStatus = nameof(PendingRestoreStatus.Pending);

    private const int StatusMaxLength = 20;
    private const int CommitShaMaxLength = 64;
    private const int BranchNameMaxLength = 500;

    public void Configure(EntityTypeBuilder<PendingRestore> builder)
    {
        builder.ToTable("pending_restores");

        builder.HasKey(p => p.Id);

        builder.Property(p => p.Id)
            .HasConversion(new StronglyTypedIdValueConverter<RevertedFileRestoreId>())
            .HasColumnName("id");

        builder.Property(p => p.RepositoryId)
            .HasConversion(new StronglyTypedIdValueConverter<MonitoredRepositoryId>())
            .HasColumnName("monitored_repository_id");

        builder.Property(p => p.IssueNumber)
            .HasColumnName("issue_number");

        builder.Property(p => p.Branch)
            .HasConversion(PendingRestoreValueConverters.BranchNameConverter)
            .HasMaxLength(BranchNameMaxLength)
            .HasColumnName("branch_name");

        builder.Property(p => p.ExpectedHead)
            .HasConversion(PendingRestoreValueConverters.CommitShaConverter)
            .HasMaxLength(CommitShaMaxLength)
            .IsUnicode(false)
            .HasColumnName("expected_head");

        builder.Property(p => p.Files)
            .HasConversion(PendingRestoreValueConverters.FilesConverter, PendingRestoreValueConverters.FilesComparer)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .IsRequired()
            .HasColumnName("files");

        builder.Property(p => p.RequestedAt)
            .HasColumnName("requested_at");

        builder.Property(p => p.Status)
            .HasConversion<string>()
            .HasMaxLength(StatusMaxLength)
            .HasColumnName("status");

        builder.Property(p => p.Outcome)
            .HasConversion(PendingRestoreValueConverters.OutcomeConverter)
            .HasMaxLength(int.MaxValue)
            .HasColumnType("TEXT")
            .HasColumnName("outcome");

        builder.Property(p => p.CompletedAt)
            .HasColumnName("completed_at");

        // An issue has one pending restore: a second request while one is pending is a no-op, even when two race.
        builder.HasIndex(p => new { p.RepositoryId, p.IssueNumber })
            .IsUnique()
            .HasFilter($"status = '{PendingStatus}'")
            .HasDatabaseName("ix_pending_restores_one_pending_per_issue");

        builder.HasIndex(p => p.Status)
            .HasDatabaseName("ix_pending_restores_status");
    }
}

internal static class PendingRestoreValueConverters
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static readonly ValueConverter<BranchName, string> BranchNameConverter = new(
        branch => branch.Value,
        value => BranchName.From(value));

    internal static readonly ValueConverter<CommitSha, string> CommitShaConverter = new(
        sha => sha.Value,
        value => CommitSha.From(value));

    internal static readonly ValueConverter<IReadOnlyList<RevertedFileRestoreFile>, string> FilesConverter = new(
        files => JsonSerializer.Serialize(files.Select(ToRow).ToList(), JsonOptions),
        json => FromRows(JsonSerializer.Deserialize<List<RestoreFileRow>>(json, JsonOptions)));

    internal static readonly ValueComparer<IReadOnlyList<RevertedFileRestoreFile>> FilesComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        files => files.Aggregate(0, (hash, file) => HashCode.Combine(hash, file)),
        files => files.ToList());

    internal static readonly ValueConverter<RevertedFilesRestoreOutcome?, string?> OutcomeConverter = new(
        outcome => outcome == null ? null : JsonSerializer.Serialize(outcome, JsonOptions),
        json => json == null ? null : JsonSerializer.Deserialize<RevertedFilesRestoreOutcome>(json, JsonOptions));

    private static RestoreFileRow ToRow(RevertedFileRestoreFile file) =>
        new(file.Path, file.BlobId, file.Sha256, file.Mode, file.RestoredBlobId);

    private static IReadOnlyList<RevertedFileRestoreFile> FromRows(List<RestoreFileRow>? rows) =>
        rows is null
            ? []
            : [.. rows.Select(row => new RevertedFileRestoreFile(row.Path, row.BlobId, row.Sha256, row.Mode, row.RestoredBlobId))];

    private sealed record RestoreFileRow(string Path, string BlobId, string Sha256, string Mode, string? RestoredBlobId);
}
