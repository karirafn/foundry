namespace Foundry.Modules.Monitoring.Features.Providers.Comments;

/// <summary>Who made a change to an issue, as its provider reports it.</summary>
internal abstract record TextActor
{
    private TextActor()
    {
    }

    /// <summary>A person, looked up by <paramref name="Key"/> (<see cref="IWriteAccessReader.HasWriteAccessAsync"/>).</summary>
    public sealed record Person(string Key) : TextActor;

    /// <summary>A GitHub App, which an owner installed.</summary>
    public sealed record App : TextActor;

    /// <summary>A deleted account, or an actor the read could not determine; it has no write access.</summary>
    public sealed record Unknown : TextActor;
}

internal sealed record TextEvent(TextActor Actor, DateTimeOffset At);

/// <summary>
/// The latest change to an issue's title or description (its opening by its author when it was never edited), and the
/// latest time the trigger label was added, if the read found one.
/// </summary>
internal sealed record IssueTextHistory(TextEvent LatestTextChange, TextEvent? LatestTriggerLabel)
{
    /// <summary>The newest of <paramref name="changes"/>, which hold at least the issue's opening.</summary>
    public static TextEvent Latest(IEnumerable<TextEvent> changes) =>
        changes.MaxBy(change => change.At)
        ?? throw new ArgumentException("An issue's text has at least its opening.", nameof(changes));
}
