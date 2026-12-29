using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Foundry.WebApi.Persistence;

/// <summary>
/// <see cref="RelationalDatabaseFacadeExtensions.MigrateAsync(DatabaseFacade, CancellationToken)"/> applies pending
/// migrations and ignores applied ones it does not know, so an older build would run against a schema a newer build
/// changed. This stops startup before anything is migrated when the history lists a migration this build lacks.
/// </summary>
/// <remarks>
/// A migration merged to <c>main</c> keeps its id and stays in the build: removing or renaming one makes every existing
/// install, whose history lists it, refuse to start here.
/// </remarks>
internal static class MigrationHistoryGuard
{
    public static async Task EnsureNoUnknownMigrationsAsync(DatabaseFacade database, CancellationToken cancellationToken)
    {
        IEnumerable<string> applied = await database.GetAppliedMigrationsAsync(cancellationToken);
        List<string> unknown = [.. applied.Except(database.GetMigrations(), StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        if (unknown.Count == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            "The database was migrated by a newer build of Foundry: it has applied migrations this build does not contain: "
            + $"{string.Join(", ", unknown)}. Foundry has not changed the database. "
            + "Start the build that applied them or a later one, or restore a copy of the database taken before the upgrade.");
    }
}
