namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>Which Foundry build each run was claimed by, so a merged change can be traced to the first run that carried it.</summary>
public interface IRunCommitQueries
{
    /// <summary>
    /// The runs created after <paramref name="after"/> and before <paramref name="before"/>, oldest first, each with the
    /// commit of the Foundry build that claimed it as recorded, unvalidated: <see langword="null"/> when none was.
    /// </summary>
    Task<IReadOnlyList<RunFoundryCommit>> GetRunsCreatedBetweenAsync(
        DateTimeOffset after,
        DateTimeOffset before,
        CancellationToken cancellationToken);
}

public sealed record RunFoundryCommit(Guid RunId, DateTimeOffset CreatedAt, string? FoundryCommit);
