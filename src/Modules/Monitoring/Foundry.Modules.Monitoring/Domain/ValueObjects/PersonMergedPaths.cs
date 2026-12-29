using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Domain.ValueObjects;

/// <summary>
/// The directories and files of one repository whose pull requests a person merges, even when every check passes
/// (ADR 0105). An entry ending in <c>/</c> names a directory and matches every file below it; any other entry
/// matches exactly that file. Entries are relative to the repository root and compared without regard to case.
/// </summary>
public sealed class PersonMergedPaths
{
    public const int MaxEntries = 50;
    public const int MaxEntryLength = 300;

    private static readonly char[] InvalidCharacters = ['\\', '*', '?'];

    private PersonMergedPaths(IReadOnlyList<string> entries)
    {
        Entries = entries;
    }

    public static PersonMergedPaths Empty { get; } = new([]);

    public IReadOnlyList<string> Entries { get; }

    public static Result<PersonMergedPaths> Create(IEnumerable<string> entries)
    {
        List<string> normalised = entries
            .Select(entry => entry.Trim())
            .Where(entry => entry.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string entry in normalised)
        {
            if (Validate(entry) is { } error)
            {
                return Result<PersonMergedPaths>.Fail(error);
            }
        }

        if (normalised.Count > MaxEntries)
        {
            return Result<PersonMergedPaths>.Fail(MonitoredRepositoryErrors.PersonMergedPathsTooMany(normalised.Count, MaxEntries));
        }

        return Result<PersonMergedPaths>.Ok(normalised.Count == 0 ? Empty : new PersonMergedPaths(normalised));
    }

    public bool Matches(string path) =>
        Entries.Any(entry => entry.EndsWith('/')
            ? path.StartsWith(entry, StringComparison.OrdinalIgnoreCase)
            : string.Equals(path, entry, StringComparison.OrdinalIgnoreCase));

    public bool AnyIn(IEnumerable<string> paths) => paths.Any(Matches);

    private static Error? Validate(string entry)
    {
        if (entry.Length > MaxEntryLength)
        {
            return MonitoredRepositoryErrors.PersonMergedPathTooLong(entry, MaxEntryLength);
        }

        if (entry.StartsWith('/'))
        {
            return MonitoredRepositoryErrors.PersonMergedPathAbsolute(entry);
        }

        if (entry.IndexOfAny(InvalidCharacters) >= 0)
        {
            return MonitoredRepositoryErrors.PersonMergedPathInvalidCharacter(entry);
        }

        if (entry.Split('/').Any(segment => segment is "." or ".."))
        {
            return MonitoredRepositoryErrors.PersonMergedPathRelativeSegment(entry);
        }

        return null;
    }
}
