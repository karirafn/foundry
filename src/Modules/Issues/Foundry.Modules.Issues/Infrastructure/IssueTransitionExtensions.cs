using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Issues.Infrastructure;

internal static class IssueTransitionExtensions
{
    /// <summary>
    /// Transitions <paramref name="old"/> to <paramref name="next"/>, recording <paramref name="origin"/> on the step
    /// transition row the save writes for <paramref name="next"/> (ADR 0122).
    /// </summary>
    public static Task TransitionAsync(
        this DbContext db,
        Issue old,
        Issue next,
        TransitionOrigin origin,
        IDomainEventDispatcher dispatcher,
        CancellationToken cancellationToken = default)
    {
        next.RecordTransitionOrigin(origin);
        return db.TransitionAsync(old, next, dispatcher, cancellationToken);
    }
}
