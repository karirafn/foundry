using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>One cited fact of a diagnosis, as it stood when the postmortem cited it.</summary>
internal sealed record DiagnosisEvidenceResponse(string EntryId, string Definition, decimal? Value, IReadOnlyList<Guid> RunIds);

/// <summary>A finished issue's newest diagnosis.</summary>
internal sealed record DiagnosisResponse(
    Guid IssueId,
    Guid WorkerRunId,
    string Category,
    string Summary,
    IReadOnlyList<DiagnosisEvidenceResponse> Evidence,
    IReadOnlyList<string> Friction,
    DateTimeOffset DiagnosedAt);

internal static class GetIssueDiagnosis
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/issues/{issueId:guid}/diagnosis", static async Task<Results<Ok<DiagnosisResponse>, NotFound>> (
                Guid issueId,
                DbContext dbContext,
                CancellationToken cancellationToken) =>
            {
                // SQLite cannot order by a DateTimeOffset column; an issue has few diagnoses, so the newest is picked here.
                List<Diagnosis> diagnoses = await dbContext.Set<Diagnosis>()
                    .AsNoTracking()
                    .Where(d => d.IssueId == issueId)
                    .ToListAsync(cancellationToken);

                if (diagnoses.MaxBy(d => d.DiagnosedAt) is not { } newest)
                {
                    return TypedResults.NotFound();
                }

                return TypedResults.Ok(new DiagnosisResponse(
                    newest.IssueId,
                    newest.WorkerRunId,
                    DiagnosisCategoryTokens.Table.ToToken(newest.Category),
                    newest.Summary,
                    [.. newest.Evidence.Select(e => new DiagnosisEvidenceResponse(e.EntryId, e.Definition, e.Value, e.RunIds))],
                    newest.Friction,
                    newest.DiagnosedAt));
            })
            .WithTags("Issues")
            .WithName("GetIssueDiagnosis")
            .WithSummary("Returns the finished issue's newest postmortem diagnosis, or 404 when it has none");
    }
}
