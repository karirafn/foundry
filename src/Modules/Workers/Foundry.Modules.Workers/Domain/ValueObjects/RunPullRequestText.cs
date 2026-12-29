namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The pull request text an implement run's verdict carried (<c>pullRequest</c>), as the run wrote it. It is validated
/// and scrubbed where it is used, so a later fix to the rules applies to runs already waiting.
/// </summary>
public sealed record RunPullRequestText(string? Summary, RunPullRequestDescription? Description)
{
    /// <summary>The screenshots the verdict lists, already held to the name and caption rules (ADR 0136).</summary>
    public IReadOnlyList<ListedScreenshot> Screenshots { get; init; } = [];

    public bool Equals(RunPullRequestText? other) =>
        other is not null
        && Summary == other.Summary
        && Equals(Description, other.Description)
        && Screenshots.SequenceEqual(other.Screenshots);

    public override int GetHashCode() => HashCode.Combine(Summary, Description, Screenshots.Count);
}

/// <summary>
/// The structured description fields of an implement verdict's <c>pullRequest</c>, as the run wrote them;
/// <see cref="PullRequestDescription"/> holds them once validated and scrubbed.
/// </summary>
public sealed record RunPullRequestDescription(
    string? Cause,
    IReadOnlyList<string> Changes,
    IReadOnlyList<string> Verification,
    IReadOnlyList<string> Attention,
    string? Notes,
    string? ScreenshotsSkipped = null)
{
    /// <summary>The answers to the description items triage listed, as written; a draft stored before them reads as none.</summary>
    public IReadOnlyList<RunDescriptionItemAnswer> DescriptionItems { get; init; } = [];

    /// <summary>The tests named for each acceptance criterion, as written; a draft stored before them reads as none.</summary>
    public IReadOnlyList<RunCriterionTests> CriterionTests { get; init; } = [];

    public bool Equals(RunPullRequestDescription? other) =>
        other is not null
        && Cause == other.Cause
        && Notes == other.Notes
        && ScreenshotsSkipped == other.ScreenshotsSkipped
        && Changes.SequenceEqual(other.Changes)
        && Verification.SequenceEqual(other.Verification)
        && Attention.SequenceEqual(other.Attention)
        && DescriptionItems.SequenceEqual(other.DescriptionItems)
        && CriterionTests.SequenceEqual(other.CriterionTests);

    public override int GetHashCode() =>
        HashCode.Combine(
            Cause, Notes, ScreenshotsSkipped, Changes.Count, Verification.Count, Attention.Count, DescriptionItems.Count, CriterionTests.Count);
}

/// <summary>An implement verdict's answer to one description item (<c>pullRequest.descriptionItems</c>), as the run wrote it.</summary>
public sealed record RunDescriptionItemAnswer(string Id, string Text);

/// <summary>An implement verdict's entry for one acceptance criterion (<c>pullRequest.criterionTests</c>), as the run wrote it.</summary>
public sealed record RunCriterionTests(string Id, IReadOnlyList<RunCriterionTest> Tests, string? NoTest)
{
    public bool Equals(RunCriterionTests? other) =>
        other is not null && Id == other.Id && NoTest == other.NoTest && Tests.SequenceEqual(other.Tests);

    public override int GetHashCode() => HashCode.Combine(Id, NoTest, Tests.Count);
}

/// <summary>One test an implement verdict names for a criterion, as the run wrote it.</summary>
public sealed record RunCriterionTest(string File, string Name);
