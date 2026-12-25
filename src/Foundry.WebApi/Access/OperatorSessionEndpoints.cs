using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Foundry.WebApi.Access;

internal static class OperatorSessionEndpoints
{
    public static IEndpointRouteBuilder MapOperatorSessionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/session", static async Task<Results<NoContent, ProblemHttpResult>> (
                StartOperatorSessionRequest? request,
                [FromServices] AccessKey accessKey,
                HttpContext context) =>
            {
                if (!accessKey.Matches(request?.AccessKey))
                {
                    return TypedResults.Problem(
                        title: "Access key not accepted",
                        detail: "The access key is not correct. It is in data/access-key in the WebApi folder on the Foundry host.",
                        statusCode: StatusCodes.Status401Unauthorized);
                }

                await OperatorSession.SignInAsync(context, accessKey);
                return TypedResults.NoContent();
            })
            .AllowAnonymous()
            .WithName("StartOperatorSession")
            .WithTags("Session")
            .WithSummary("Exchanges the access key for an operator session cookie")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }
}

internal sealed record StartOperatorSessionRequest(string? AccessKey);
