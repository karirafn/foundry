using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts;

public static class IssueErrors
{
    public const string NotFoundCode = "Issue.NotFound";
    public const string WrongStateCode = "Issue.WrongState";
    public const string InvalidStatesCode = "Issue.InvalidStates";
    public const string InvalidCursorCode = "Issue.InvalidCursor";
    public const string InvalidSearchCode = "Issue.InvalidSearch";
    public const string FiltersRequireResolvedStatesCode = "Issue.FiltersRequireResolvedStates";
    public const string MixedStatesCode = "Issue.MixedStates";
    public const string BranchDiscardFailedCode = "Issue.BranchDiscardFailed";
    public const string StaleHeadCode = "Issue.StaleHead";
    public const string RestorePendingCode = "Issue.RestorePending";
    public const string ChecksRunNotFoundCode = "Issue.ChecksRunNotFound";
    public const string ChecksRunNotRerunnableCode = "Issue.ChecksRunNotRerunnable";

    public static Error NotFound(IssueId id) =>
        new(NotFoundCode, $"Issue with ID '{id.Value}' was not found.");

    public static Error WrongState(IssueId id, string expectedState) =>
        new(WrongStateCode, $"Issue with ID '{id.Value}' is not in the '{expectedState}' state.");

    public static Error StaleHead(IssueId id, string headSha) =>
        new(StaleHeadCode, $"Head '{headSha}' is not the verified head of issue '{id.Value}'; reload the issue.");

    public static Error RestorePending(IssueId id) =>
        new(RestorePendingCode, $"Issue '{id.Value}' already has a restore of reverted files pending.");

    public static Error ChecksRunNotFound(IssueId id) =>
        new(ChecksRunNotFoundCode, $"The checks run of issue '{id.Value}' no longer exists.");

    public static Error ChecksRunNotRerunnable(IssueId id) =>
        new(ChecksRunNotRerunnableCode, $"The checks run of issue '{id.Value}' did not end could-not-run, so it cannot run again.");

    public static Error InvalidStates(IEnumerable<string> unknownNames)
    {
        const int MaxEchoed = 5;
        List<string> names = unknownNames.Take(MaxEchoed + 1).ToList();
        bool truncated = names.Count > MaxEchoed;
        IEnumerable<string> echoed = truncated ? names.Take(MaxEchoed) : names;
        string suffix = truncated ? $" (and more)" : ".";
        return new(InvalidStatesCode, $"Unknown state value(s): {string.Join(", ", echoed)}{suffix}");
    }

    public static Error InvalidCursor() =>
        new(InvalidCursorCode, "The provided cursor is malformed or expired.");

    public static Error InvalidSearch(int maxLength) =>
        new(InvalidSearchCode, $"The search text must be at most {maxLength} characters.");

    public static Error FiltersRequireResolvedStates() =>
        new(FiltersRequireResolvedStatesCode, "The search and merged filters apply only to resolved states, such as states=completed.");

    public static Error MixedStates() =>
        new(MixedStatesCode, "States must all be active or all be resolved — mixing active and resolved states is not supported.");

    public static Error BranchDiscardFailed(IssueId id, string branchName, string reason) =>
        new(BranchDiscardFailedCode, $"Could not discard branch '{branchName}' for issue '{id.Value}': {reason}");
}
