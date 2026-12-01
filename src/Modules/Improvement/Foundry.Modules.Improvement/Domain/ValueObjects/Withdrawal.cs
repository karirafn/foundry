namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>Why a <c>retrospective</c> withdrew an open suggestion: its problem is resolved, or another suggestion supersedes it.</summary>
internal abstract record Withdrawal
{
    private Withdrawal()
    {
    }

    /// <summary>The reason recorded in the suggestion's state history.</summary>
    public abstract string Reason { get; }

    /// <summary>The cited entries show the problem is gone.</summary>
    internal sealed record Resolved(IReadOnlyList<EvidenceSnapshot> Evidence) : Withdrawal
    {
        public override string Reason => $"resolved: {string.Join(", ", Evidence.Select(e => e.EntryId))}";
    }

    internal sealed record Superseded(SuggestionId By) : Withdrawal
    {
        public override string Reason => $"superseded by {By.Value}";
    }
}
