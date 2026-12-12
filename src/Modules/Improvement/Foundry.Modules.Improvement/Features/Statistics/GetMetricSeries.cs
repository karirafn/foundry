using Foundry.Modules.Improvement.Domain.Snapshots;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Statistics;

/// <summary>
/// Reads the stored Metric Snapshots of the selected entries over a range of daily or weekly buckets, plus the
/// still-open current bucket computed live. An <c>ids</c> value ending in <c>.*</c> selects a family by its prefix.
/// </summary>
internal static class GetMetricSeries
{
    public const int MaxDailyBuckets = 90;
    public const int MaxWeeklyBuckets = 260;

    private const string FamilySuffix = ".*";

    internal sealed record Response(string Bucket, IReadOnlyList<SeriesResponse> Series);

    /// <summary>
    /// One entry's series. <see cref="Definition"/> and <see cref="Direction"/> are the newest point's; a point stored
    /// under another definition carries its own. <see cref="RepositorySlug"/> is resolved at read time, removed
    /// repositories included, and is <see langword="null"/> when the repository is no longer known.
    /// </summary>
    internal sealed record SeriesResponse(
        string Id,
        string Key,
        Guid? RepositoryId,
        string? RepositorySlug,
        string Direction,
        string Definition,
        IReadOnlyList<PointResponse> Points);

    /// <summary>A bucket's figure; <see cref="Live"/> marks the open bucket, computed up to now and not stored.</summary>
    internal sealed record PointResponse(
        DateTimeOffset BucketStart,
        decimal? Value,
        decimal? Denominator,
        int? UnknownCount,
        bool NoData,
        bool Live,
        string? Definition);

    internal sealed record Request(IReadOnlyList<string> Ids, BucketKind Kind, DateTimeOffset From, DateTimeOffset To)
    {
        public bool Selects(string entryId) => Ids.Any(id => id.EndsWith(FamilySuffix, StringComparison.Ordinal)
            ? entryId.StartsWith(id[..^1], StringComparison.Ordinal)
            : entryId == id);
    }

    public static Result<Request> Parse(string[]? ids, string? bucket, DateTimeOffset? from, DateTimeOffset? to)
    {
        List<string> selected = [.. (ids ?? [])
            .SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.Ordinal)];

        if (selected.Count == 0)
        {
            return Invalid("Name at least one entry id or family (an id ending in '.*') in ids.");
        }

        if (selected.Any(id => id == FamilySuffix || id == "*"))
        {
            return Invalid("A family needs a prefix before '.*'.");
        }

        if (BucketKindTokens.Table.FromToken(bucket) is not { } kind)
        {
            return Invalid("The bucket must be 'day' or 'week'.");
        }

        if (from is not { } start || to is not { } end)
        {
            return Invalid("Both from and to are required.");
        }

        if (end <= start)
        {
            return Invalid("The range must end after it starts.");
        }

        int max = kind == BucketKind.Day ? MaxDailyBuckets : MaxWeeklyBuckets;

        if (Buckets(kind, start, end).Count() > max)
        {
            return Invalid($"The range covers more than {max} {(kind == BucketKind.Day ? "daily" : "weekly")} buckets.");
        }

        return Result<Request>.Ok(new Request(selected, kind, start, end));
    }

    public static async Task<Response> ReadAsync(
        Request request,
        DbContext dbContext,
        MetricsPacketBuilder builder,
        IMonitoredRepositoryListQueries repositoryListQueries,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        DateTimeOffset firstStart = SnapshotBucket.Containing(request.Kind, request.From).Start;
        List<MetricSnapshot> stored = [];

        foreach (string id in request.Ids)
        {
            IQueryable<MetricSnapshot> query = dbContext.Set<MetricSnapshot>()
                .AsNoTracking()
                .Where(s => s.BucketKind == request.Kind && s.BucketStart >= firstStart && s.BucketStart < request.To);

            if (id.EndsWith(FamilySuffix, StringComparison.Ordinal))
            {
                string prefix = id[..^1];
                query = query.Where(s => s.EntryId.StartsWith(prefix));
            }
            else
            {
                query = query.Where(s => s.EntryId == id);
            }

            stored.AddRange(await query.ToListAsync(cancellationToken));
        }

        List<Point> points =
        [
            .. stored
                .DistinctBy(s => (s.EntryId, s.BucketStart))
                .Select(s => new Point(
                    s.EntryId,
                    s.Key,
                    s.RepositoryId?.Value,
                    s.Direction,
                    s.Definition,
                    new PointResponse(s.BucketStart, s.Value, s.Denominator, s.UnknownCount, s.NoData, false, null))),
            .. await LiveAsync(request, builder, now, cancellationToken),
        ];

        List<SeriesResponse> series =
        [
            .. points
                .GroupBy(p => p.EntryId, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(ToSeries),
        ];

        if (series.Any(s => s.RepositoryId is not null))
        {
            Dictionary<Guid, string> slugs = (await repositoryListQueries.GetRepositoriesIncludingRemovedAsync(cancellationToken))
                .ToDictionary(r => r.Id.Value, r => r.Slug);
            series = [.. series.Select(s => s.RepositoryId is { } id && slugs.TryGetValue(id, out string? slug)
                ? s with { RepositorySlug = slug }
                : s)];
        }

        return new Response(BucketKindTokens.Table.ToToken(request.Kind), series);
    }

    private static async Task<IEnumerable<Point>> LiveAsync(
        Request request,
        MetricsPacketBuilder builder,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        SnapshotBucket open = SnapshotBucket.Containing(request.Kind, now);

        if (open.Start >= request.To || open.End <= request.From || now <= open.Start)
        {
            return [];
        }

        Result<IReadOnlyList<MetricEntry>> computed = await builder.RecomputeAsync(open.Start, now, cancellationToken);

        if (computed is not Result<IReadOnlyList<MetricEntry>>.Success { Value: { } entries })
        {
            return [];
        }

        return entries
            .Where(e => request.Selects(e.Id.Value))
            .Select(e => new Point(
                e.Id.Value,
                e.Family.Key,
                e.RepositoryId?.Value,
                e.Direction,
                e.Definition,
                new PointResponse(open.Start, e.Value, e.Denominator, e.UnknownCount, e.NoData, true, null)));
    }

    private static SeriesResponse ToSeries(IGrouping<string, Point> entry)
    {
        List<Point> ordered = [.. entry.OrderBy(p => p.Figure.BucketStart)];
        Point newest = ordered[^1];

        return new SeriesResponse(
            entry.Key,
            newest.Key,
            newest.RepositoryId,
            null,
            DirectionToken(newest.Direction),
            newest.Definition,
            [
                .. ordered.Select(p => p.Definition == newest.Definition ? p.Figure : p.Figure with { Definition = p.Definition }),
            ]);
    }

    private static string DirectionToken(MetricDirection direction) => direction switch
    {
        MetricDirection.HigherIsBetter => "higher",
        MetricDirection.LowerIsBetter => "lower",
        _ => "none",
    };

    private static IEnumerable<SnapshotBucket> Buckets(BucketKind kind, DateTimeOffset from, DateTimeOffset to)
    {
        for (SnapshotBucket bucket = SnapshotBucket.Containing(kind, from); bucket.Start < to; bucket = bucket.Next())
        {
            yield return bucket;
        }
    }

    private static Result<Request> Invalid(string message) =>
        Result<Request>.Fail(new Error("Improvement.InvalidSeriesRequest", message));

    private sealed record Point(
        string EntryId,
        string Key,
        Guid? RepositoryId,
        MetricDirection Direction,
        string Definition,
        PointResponse Figure);

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/statistics/series", static async Task<Results<Ok<Response>, ProblemHttpResult>> (
                [FromQuery(Name = "ids")] string[]? ids,
                [FromQuery(Name = "bucket")] string? bucket,
                [FromQuery(Name = "from")] DateTimeOffset? from,
                [FromQuery(Name = "to")] DateTimeOffset? to,
                DbContext dbContext,
                MetricsPacketBuilder builder,
                IMonitoredRepositoryListQueries repositoryListQueries,
                TimeProvider timeProvider,
                CancellationToken cancellationToken) =>
            {
                Result<Request> parsed = Parse(ids, bucket, from, to);

                if (parsed is Result<Request>.Failure invalid)
                {
                    return invalid.Error.ToProblem(StatusCodes.Status400BadRequest);
                }

                Request request = ((Result<Request>.Success)parsed).Value;
                return TypedResults.Ok(await ReadAsync(
                    request,
                    dbContext,
                    builder,
                    repositoryListQueries,
                    timeProvider.GetUtcNow(),
                    cancellationToken));
            })
            .WithTags("Statistics")
            .WithName("GetMetricSeries")
            .WithSummary("Returns the stored daily or weekly Metric Snapshots of the selected entries or families over a range, and the open bucket computed live")
            .Produces<Response>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);
    }
}
