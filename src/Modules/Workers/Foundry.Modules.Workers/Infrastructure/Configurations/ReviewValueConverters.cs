using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

/// <summary>
/// Stores a review run's supplied facts and its recorded verdict as JSON (ADR 0114), with enum values in the verdict
/// schema's own snake_case tokens so the column reads like the run's <c>structured_output</c>. Both values are
/// immutable, so a snapshot is the value itself.
/// </summary>
internal static class ReviewValueConverters
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    // EF stores null without calling the converter, so the lambdas never see null.
    internal static readonly ValueConverter<SuppliedReviewFacts?, string> SuppliedFactsConverter = new(
        facts => SerializeFacts(facts!),
        json => DeserializeFacts(json));

    internal static readonly ValueComparer<SuppliedReviewFacts?> SuppliedFactsComparer = new(
        (left, right) => Equals(left, right),
        facts => facts == null ? 0 : facts.GetHashCode(),
        facts => facts);

    internal static readonly ValueConverter<RecordedReviewVerdict?, string> VerdictConverter = new(
        verdict => JsonSerializer.Serialize(verdict, JsonOptions),
        json => DeserializeVerdict(json));

    internal static readonly ValueComparer<RecordedReviewVerdict?> VerdictComparer = new(
        (left, right) => Equals(left, right),
        verdict => verdict == null ? 0 : verdict.GetHashCode(),
        verdict => verdict);

    internal static string SerializeFacts(SuppliedReviewFacts facts) =>
        JsonSerializer.Serialize(
            new StoredFacts(
                facts.PullRequestUrl.Value,
                facts.ReviewedCommit.Value,
                facts.PatchId?.Value,
                [.. facts.ClassifiedPaths.Select(path => new StoredPath(path.Path.Status, path.Path.Path, path.Class))],
                [.. facts.Criteria.Select(criterion => new StoredCriterion(criterion.Number, criterion.Text))],
                [.. facts.AddedLines.Select(range => new StoredLineRange(range.Path, range.Start, range.End))],
                facts.ChecksPassed,
                facts.DependencyScan is null ? null : StoreScan(facts.DependencyScan)),
            JsonOptions);

    internal static SuppliedReviewFacts DeserializeFacts(string json)
    {
        StoredFacts stored = JsonSerializer.Deserialize<StoredFacts>(json, JsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize the supplied review facts.");

        return new SuppliedReviewFacts(
            PullRequestUrl.From(stored.PullRequestUrl),
            CommitSha.From(stored.ReviewedCommit),
            stored.PatchId is null ? null : PatchId.From(stored.PatchId),
            [.. stored.Paths.Select(path => new ClassifiedPath(new ChangedPath(path.Status, path.Path), path.Class))],
            [.. stored.Criteria.Select(criterion => new AcceptanceCriterion(criterion.Number, criterion.Text))],
            [.. (stored.AddedLines ?? []).Select(range => new AddedLineRange(range.Path, range.Start, range.End))],
            stored.ChecksPassed ?? false,
            stored.DependencyScan is null ? null : ReadScan(stored.DependencyScan));
    }

    private static StoredDependencyScan StoreScan(DependencyScanFacts scan) =>
        new(
            [.. scan.Tools.Select(tool => new StoredToolScan(tool.Tool, StatusToken(tool.Status), (tool.Status as ScanStatus.FailedStatus)?.Reason))],
            [.. scan.Introduced.Select(finding => new StoredIntroducedFinding(
                finding.Id,
                finding.Ecosystem,
                finding.PackageId,
                finding.ResolvedVersions,
                finding.Severity,
                finding.AdvisoryUrl,
                finding.Projects))],
            scan.PreExistingCount);

    private static DependencyScanFacts ReadScan(StoredDependencyScan stored) =>
        new(
            [.. stored.Tools.Select(tool => new ToolScanStatus(tool.Tool, ReadStatus(tool.Status, tool.Reason)))],
            [.. stored.Introduced.Select(finding => new IntroducedFinding(
                ReadFindingNumber(finding.Id),
                finding.Ecosystem,
                finding.Package,
                finding.Versions,
                finding.Severity,
                finding.Advisory,
                finding.Projects))],
            stored.PreExistingCount);

    private static string StatusToken(ScanStatus status) => status switch
    {
        ScanStatus.ScannedStatus => "scanned",
        ScanStatus.UnchangedStatus => "unchanged",
        ScanStatus.NotApplicableStatus => "not_applicable",
        ScanStatus.FailedStatus => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown scan status."),
    };

    private static ScanStatus ReadStatus(string token, ScanFailureReason? reason) => (token, reason) switch
    {
        ("scanned", null) => ScanStatus.Scanned,
        ("unchanged", null) => ScanStatus.Unchanged,
        ("not_applicable", null) => ScanStatus.NotApplicable,
        ("failed", { } failure) => ScanStatus.Failed(failure),
        _ => throw new InvalidOperationException($"Unknown stored scan status '{token}'."),
    };

    private static int ReadFindingNumber(string id) =>
        id.StartsWith(IntroducedFinding.IdPrefix, StringComparison.Ordinal)
        && int.TryParse(id.AsSpan(IntroducedFinding.IdPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? number
            : throw new InvalidOperationException($"Unknown stored scan finding id '{id}'.");

    private static RecordedReviewVerdict DeserializeVerdict(string json) =>
        JsonSerializer.Deserialize<RecordedReviewVerdict>(json, JsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize the review verdict.");

    // AddedLines is null in facts recorded before the Publisher reported added lines, and ChecksPassed in facts recorded
    // before the checks result reached the review; neither had passing checks to delegate to. DependencyScan is null in
    // facts recorded before the scan step, and in a carried approval's.
    private sealed record StoredFacts(
        string PullRequestUrl,
        string ReviewedCommit,
        string? PatchId,
        IReadOnlyList<StoredPath> Paths,
        IReadOnlyList<StoredCriterion> Criteria,
        IReadOnlyList<StoredLineRange>? AddedLines,
        bool? ChecksPassed,
        StoredDependencyScan? DependencyScan);

    private sealed record StoredDependencyScan(
        IReadOnlyList<StoredToolScan> Tools,
        IReadOnlyList<StoredIntroducedFinding> Introduced,
        int PreExistingCount);

    private sealed record StoredToolScan(DependencyScanTool Tool, string Status, ScanFailureReason? Reason);

    private sealed record StoredIntroducedFinding(
        string Id,
        DependencyScanTool Ecosystem,
        string Package,
        IReadOnlyList<string> Versions,
        ScanSeverity Severity,
        string Advisory,
        IReadOnlyList<string> Projects);

    private sealed record StoredPath(ChangeStatus Status, string Path, ChangedFileClass Class);

    private sealed record StoredCriterion(int Number, string Text);

    private sealed record StoredLineRange(string Path, int Start, int End);
}
