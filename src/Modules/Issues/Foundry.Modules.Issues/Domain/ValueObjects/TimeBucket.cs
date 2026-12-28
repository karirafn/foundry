namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>Whose time an issue's state counts toward.</summary>
public enum TimeBucket
{
    ClaudeWorking,
    FoundryCode,
    Waiting,
    You,
}
