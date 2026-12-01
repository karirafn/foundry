namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>The Worker Roles whose verdicts become suggestions.</summary>
internal enum ImprovementRole
{
    Postmortem,
    Retrospective,
}

internal static class ImprovementRoleTokens
{
    public static TokenTable<ImprovementRole> Table { get; } = new(
        ("postmortem", ImprovementRole.Postmortem),
        ("retrospective", ImprovementRole.Retrospective));
}
