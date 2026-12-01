using Foundry.Modules.Issues.Domain.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Foundry.Modules.Issues.Infrastructure;

/// <summary>
/// Adds one <see cref="IssueStepTransition"/> for every <see cref="Issue"/> a save adds, so the row commits or rolls
/// back with the state it records. Every write path that adds an issue (a transition, a newly detected issue) is
/// covered without knowing about the log (ADR 0123). An asynchronous save also writes the issue's
/// <see cref="Contracts.Events.IssueFinished"/> when the added state is a terminal entry.
/// </summary>
internal sealed class IssueStepTransitionInterceptor : SaveChangesInterceptor
{
    public static IssueStepTransitionInterceptor Instance { get; } = new();

    private IssueStepTransitionInterceptor()
    {
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        RecordAddedIssues(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Issue> added = RecordAddedIssues(eventData.Context);

        if (eventData.Context is { } context)
        {
            await IssueFinishedRaiser.StageAsync(context, added, cancellationToken);
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static List<Issue> RecordAddedIssues(DbContext? context)
    {
        if (context is null)
        {
            return [];
        }

        List<Issue> added = [];

        foreach (EntityEntry<Issue> entry in context.ChangeTracker.Entries<Issue>().Where(e => e.State == EntityState.Added).ToList())
        {
            Issue issue = entry.Entity;
            string state = entry.Metadata.GetDiscriminatorValue() as string
                ?? throw new InvalidOperationException($"Issue state {entry.Metadata.ClrType.Name} has no discriminator.");
            context.Add(IssueStepTransition.Entered(issue, state));
            added.Add(issue);
        }

        return added;
    }
}
