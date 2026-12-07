using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foundry.WebApi;

/// <summary>
/// Answers a request that lost a race to another writer of the same row (ADR 0137) with a 409, so the operator
/// reloads instead of seeing a server error. Every other exception is left to the rest of the pipeline.
/// </summary>
internal sealed class ConcurrencyConflictExceptionHandler(IProblemDetailsService problemDetailsService) : IExceptionHandler
{
    private const string ConflictDetail = "The resource changed while the request ran; reload and try again.";

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not DbUpdateConcurrencyException)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Detail = ConflictDetail,
            },
        });
    }
}
