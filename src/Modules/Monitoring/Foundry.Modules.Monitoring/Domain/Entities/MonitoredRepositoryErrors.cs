using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Domain.Entities;

internal static class MonitoredRepositoryErrors
{
    internal const string InvalidMaxConcurrentWorkersCode = "Repository.InvalidMaxConcurrentWorkers";
    internal const string PollIntervalNotPositiveCode = "Repository.PollIntervalNotPositive";
    internal const string PollIntervalTooLargeCode = "Repository.PollIntervalTooLarge";
    internal const string AlreadyRemovedCode = "Repository.AlreadyRemoved";
    internal const string NotRemovedCode = "Repository.NotRemoved";
    internal const string PersonMergedPathsTooManyCode = "Repository.PersonMergedPathsTooMany";
    internal const string PersonMergedPathTooLongCode = "Repository.PersonMergedPathTooLong";
    internal const string PersonMergedPathAbsoluteCode = "Repository.PersonMergedPathAbsolute";
    internal const string PersonMergedPathInvalidCharacterCode = "Repository.PersonMergedPathInvalidCharacter";
    internal const string PersonMergedPathRelativeSegmentCode = "Repository.PersonMergedPathRelativeSegment";

    internal static Error InvalidMaxConcurrentWorkers(int value) =>
        new(
            InvalidMaxConcurrentWorkersCode,
            $"Max concurrent workers must be between {MonitoredRepository.MinMaxConcurrentWorkers} and {MonitoredRepository.MaxMaxConcurrentWorkers}, but was {value}.");

    internal static Error PollIntervalNotPositive() =>
        new(PollIntervalNotPositiveCode, "Poll interval must be a positive number of seconds.");

    internal static Error PollIntervalTooLarge(int maxSeconds) =>
        new(PollIntervalTooLargeCode, $"Poll interval must not exceed {maxSeconds} seconds.");

    internal static Error AlreadyRemoved() =>
        new(AlreadyRemovedCode, "The repository has already been removed.");

    internal static Error NotRemoved() =>
        new(NotRemovedCode, "Only a removed repository can be restored.");

    internal static Error PersonMergedPathsTooMany(int count, int max) =>
        new(PersonMergedPathsTooManyCode, $"Paths only you merge holds {count} entries, but at most {max} are allowed.");

    internal static Error PersonMergedPathTooLong(string entry, int max) =>
        new(PersonMergedPathTooLongCode, $"The path '{entry}' is longer than {max} characters.");

    internal static Error PersonMergedPathAbsolute(string entry) =>
        new(PersonMergedPathAbsoluteCode, $"The path '{entry}' starts with '/'; write it from the repository root without a leading '/'.");

    internal static Error PersonMergedPathInvalidCharacter(string entry) =>
        new(PersonMergedPathInvalidCharacterCode, $"The path '{entry}' contains '\\', '*' or '?'; use '/' between folders and no wildcards.");

    internal static Error PersonMergedPathRelativeSegment(string entry) =>
        new(PersonMergedPathRelativeSegmentCode, $"The path '{entry}' has a '.' or '..' segment; write it from the repository root.");
}
