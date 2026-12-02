using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

using Microsoft.AspNetCore.Http;

namespace Foundry.Modules.Improvement.Features.Suggestions;

internal static class SuggestionErrors
{
    public const string InvalidFilterCode = "Improvement.InvalidSuggestionFilter";
    public const string NotDismissableCode = "Improvement.SuggestionNotDismissable";

    public static Error InvalidFilter(string detail) => new(InvalidFilterCode, detail);

    public static Error NotDismissable(string state) =>
        new(NotDismissableCode, $"Only an open suggestion can be dismissed; this one is {state}.");

    public static int StatusCodeOf(Error error) =>
        error.Code switch
        {
            SuggestionFilingErrors.NotFoundCode => StatusCodes.Status404NotFound,
            NotDismissableCode => StatusCodes.Status409Conflict,
            InvalidFilterCode or DismissalReason.InvalidCode => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status500InternalServerError,
        };
}
