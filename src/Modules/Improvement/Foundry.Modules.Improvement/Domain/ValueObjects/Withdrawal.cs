using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>
/// Why a <c>retrospective</c> withdrew an open suggestion: its problem is resolved, another suggestion supersedes it, or
/// the source already implements it.
/// </summary>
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

    /// <summary>
    /// The source the run read already holds the change; <see cref="Note"/> says in one sentence what implements it, so
    /// an operator can audit the call from the state history.
    /// </summary>
    internal sealed record Implemented : Withdrawal
    {
        public const string InvalidCode = "Improvement.InvalidImplementedNote";
        public const int NoteMaxLength = 200;

        private Implemented(string note)
        {
            Note = note;
        }

        public string Note { get; }

        public override string Reason => $"implemented: {Note}";

        public static Result<Implemented> Parse(string? note)
        {
            string trimmed = note?.Trim() ?? string.Empty;

            return trimmed.Length is 0 or > NoteMaxLength
                ? Result<Implemented>.Fail(new Error(InvalidCode, $"The note must be 1 to {NoteMaxLength} characters."))
                : Result<Implemented>.Ok(new Implemented(trimmed));
        }
    }
}
