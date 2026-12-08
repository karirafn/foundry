using System.Globalization;
using System.Linq.Expressions;
using System.Text;

using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Suggestions;

/// <summary>
/// Lists suggestions in the code ranking (<see cref="SuggestionRanking"/>), filtered by state, target and the role run
/// that changed them, a page at a time. The sighting count the ranking uses is not a column, so the filtered set is ranked in memory and the opaque
/// cursor is the offset into that order.
/// </summary>
internal static class ListSuggestions
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    public const string FoundryTarget = "foundry";

    private const string CursorPrefix = "offset:";

    internal sealed record Response(IReadOnlyList<SuggestionSummary> Items, string? NextCursor, int Total);

    internal sealed record Filter(
        IReadOnlyList<SuggestionState> States,
        SuggestionTarget? Target,
        Guid? Run,
        SuggestionChangeFilter? Change,
        int Offset,
        int Limit);

    public static Result<Filter> Parse(string[]? states, string? target, string? run, string? change, string? cursor, int? limit)
    {
        List<SuggestionState> parsedStates = [];

        foreach (string token in states ?? [])
        {
            if (SuggestionStateTokens.Table.FromToken(token) is not { } state)
            {
                return Result<Filter>.Fail(SuggestionErrors.InvalidFilter($"Unknown state '{token}'."));
            }

            parsedStates.Add(state);
        }

        SuggestionTarget? parsedTarget = null;

        if (!string.IsNullOrWhiteSpace(target))
        {
            if (string.Equals(target, FoundryTarget, StringComparison.OrdinalIgnoreCase))
            {
                parsedTarget = SuggestionTarget.Foundry;
            }
            else if (Guid.TryParse(target, out Guid repositoryId))
            {
                parsedTarget = SuggestionTarget.Repository(MonitoredRepositoryId.From(repositoryId));
            }
            else
            {
                return Result<Filter>.Fail(SuggestionErrors.InvalidFilter($"The target must be '{FoundryTarget}' or a repository id."));
            }
        }

        Guid? parsedRun = null;

        if (!string.IsNullOrWhiteSpace(run))
        {
            if (!Guid.TryParse(run, out Guid runId))
            {
                return Result<Filter>.Fail(SuggestionErrors.InvalidFilter("The run must be a worker run id."));
            }

            parsedRun = runId;
        }

        SuggestionChangeFilter? parsedChange = null;

        if (!string.IsNullOrWhiteSpace(change))
        {
            if (SuggestionChangeFilterTokens.Table.FromToken(change) is not { } known)
            {
                return Result<Filter>.Fail(SuggestionErrors.InvalidFilter($"Unknown change '{change}'."));
            }

            if (parsedRun is null)
            {
                return Result<Filter>.Fail(SuggestionErrors.InvalidFilter("A change filter needs a run."));
            }

            parsedChange = known;
        }

        if (limit is < 1 or > MaxLimit)
        {
            return Result<Filter>.Fail(SuggestionErrors.InvalidFilter($"The limit must be 1 to {MaxLimit}."));
        }

        if (DecodeCursor(cursor) is not { } offset)
        {
            return Result<Filter>.Fail(SuggestionErrors.InvalidFilter("The cursor is not valid."));
        }

        return Result<Filter>.Ok(new Filter(
            parsedStates,
            parsedTarget,
            parsedRun,
            parsedChange,
            offset,
            limit ?? DefaultLimit));
    }

    public static string EncodeCursor(int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(CursorPrefix + offset.ToString(CultureInfo.InvariantCulture)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // A missing cursor is the first page; anything that does not decode to a non-negative offset is refused.
    private static int? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return 0;
        }

        string base64 = cursor.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');

        Span<byte> buffer = stackalloc byte[64];

        if (cursor.Length > 80 || !Convert.TryFromBase64String(base64, buffer, out int written))
        {
            return null;
        }

        string decoded = Encoding.UTF8.GetString(buffer[..written]);

        return decoded.StartsWith(CursorPrefix, StringComparison.Ordinal)
            && int.TryParse(decoded[CursorPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int offset)
            ? offset
            : null;
    }

    public static async Task<Response> ListAsync(
        Filter filter,
        DbContext dbContext,
        SuggestionSummaries summaries,
        CancellationToken cancellationToken)
    {
        IQueryable<Suggestion> query = dbContext.Set<Suggestion>().AsNoTracking();

        if (filter.States.Count > 0)
        {
            List<SuggestionState> states = [.. filter.States];
            query = query.Where(s => states.Contains(s.State));
        }

        if (filter.Target is { } target)
        {
            MonitoredRepositoryId? repositoryId = target.RepositoryId;
            query = repositoryId is null
                ? query.Where(s => s.TargetRepositoryId == null)
                : query.Where(s => s.TargetRepositoryId == repositoryId);
        }

        if (filter.Run is { } runId)
        {
            query = query.Where(ChangedBy(runId, filter.Change));
        }

        IReadOnlyList<Suggestion> ranked = SuggestionRanking.Rank(await query.ToListAsync(cancellationToken));
        List<Suggestion> page = [.. ranked.Skip(filter.Offset).Take(filter.Limit)];
        int nextOffset = filter.Offset + page.Count;

        return new Response(
            await summaries.DescribeAsync(page, cancellationToken),
            page.Count > 0 && nextOffset < ranked.Count ? EncodeCursor(nextOffset) : null,
            ranked.Count);
    }

    private static Expression<Func<Suggestion, bool>> ChangedBy(Guid workerRunId, SuggestionChangeFilter? change)
    {
        Guid? runId = workerRunId;

        // Raised: the history row with no earlier state, recorded by the run. Re-sighted: a counted sighting by the run on
        // a suggestion the run did not raise. Withdrawn: a move into withdrawn recorded by the run.
        return change switch
        {
            SuggestionChangeFilter.Raised => s =>
                s.StateHistory.Any(c => c.WorkerRunId == runId && c.From == null && c.To == SuggestionState.Open),
            SuggestionChangeFilter.Resighted => s =>
                s.Sightings.Any(g => g.WorkerRunId == runId && g.Counted)
                && !s.StateHistory.Any(c => c.WorkerRunId == runId && c.From == null && c.To == SuggestionState.Open),
            SuggestionChangeFilter.Withdrawn => s =>
                s.StateHistory.Any(c => c.WorkerRunId == runId && c.To == SuggestionState.Withdrawn),
            _ => s =>
                s.StateHistory.Any(c => c.WorkerRunId == runId
                    && ((c.From == null && c.To == SuggestionState.Open) || c.To == SuggestionState.Withdrawn))
                || s.Sightings.Any(g => g.WorkerRunId == runId && g.Counted),
        };
    }

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/suggestions", static async Task<Results<Ok<Response>, ProblemHttpResult>> (
                [FromQuery(Name = "state")] string[]? state,
                [FromQuery(Name = "target")] string? target,
                [FromQuery(Name = "run")] string? run,
                [FromQuery(Name = "change")] string? change,
                [FromQuery(Name = "cursor")] string? cursor,
                [FromQuery(Name = "limit")] int? limit,
                DbContext dbContext,
                SuggestionSummaries summaries,
                CancellationToken cancellationToken) =>
            {
                Result<Filter> parsed = Parse(state, target, run, change, cursor, limit);

                if (parsed is Result<Filter>.Failure invalid)
                {
                    return invalid.Error.ToProblem(StatusCodes.Status400BadRequest);
                }

                Filter filter = ((Result<Filter>.Success)parsed).Value;
                return TypedResults.Ok(await ListAsync(filter, dbContext, summaries, cancellationToken));
            })
            .WithTags("Suggestions")
            .WithName("ListSuggestions")
            .WithSummary("Lists suggestions in ranking order (benefit, then sightings, then effort, then age), filtered by state, target and the role run that changed them")
            .Produces<Response>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);
    }
}
