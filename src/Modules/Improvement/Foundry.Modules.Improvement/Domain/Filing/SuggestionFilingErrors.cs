using Foundry.Shared;

using Microsoft.AspNetCore.Http;

namespace Foundry.Modules.Improvement.Domain.Filing;

internal static class SuggestionFilingErrors
{
    public const string NotFoundCode = "Improvement.SuggestionNotFound";
    public const string NotOpenCode = "Improvement.SuggestionNotOpen";
    public const string RequestPendingCode = "Improvement.FilingRequestPending";
    public const string TargetRefusedCode = "Improvement.FilingTargetRefused";
    public const string NotRequestedCode = "Improvement.FilingNotRequested";

    public static readonly Error NotFound = new(NotFoundCode, "No suggestion has this id.");

    public static readonly Error RequestPending =
        new(RequestPendingCode, "An issue for this suggestion is already being filed.");

    public static readonly Error NotRequested =
        new(NotRequestedCode, "No issue has been requested for this suggestion.");

    public static Error NotOpen(string state) =>
        new(NotOpenCode, $"Only an open suggestion can become an issue; this one is {state}.");

    public static Error TargetRefused(string reason) => new(TargetRefusedCode, reason);

    public static int StatusCodeOf(Error error) =>
        error.Code switch
        {
            NotFoundCode or NotRequestedCode => StatusCodes.Status404NotFound,
            NotOpenCode or RequestPendingCode or TargetRefusedCode => StatusCodes.Status409Conflict,
            IssueText.InvalidCode => StatusCodes.Status422UnprocessableEntity,
            _ => StatusCodes.Status500InternalServerError,
        };
}
