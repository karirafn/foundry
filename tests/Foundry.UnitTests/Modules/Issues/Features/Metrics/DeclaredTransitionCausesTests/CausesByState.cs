using System.Reflection;
using System.Runtime.CompilerServices;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.Metrics;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.DeclaredTransitionCausesTests;

public sealed class CausesByState
{
    private static readonly string[] ChecksOutcomeStates = ["review", "review_queued", "review_in_progress", "merge_pending"];
    private static readonly string[] RevisionTriggerStates =
        ["revision_queued", "revision_blocked", "revision_in_progress", "publish_failed", "publish_blocked"];
    private static readonly string[] FailureStates =
        ["failed", "continuable_failed", "revision_failed", "review_failed", "triage_failed"];

    /// <summary>The discriminator of every variant of a closed union, read from an instance of each nested variant.</summary>
    private static IEnumerable<string> DiscriminatorsOf<TUnion>() =>
        typeof(TUnion)
            .GetNestedTypes(BindingFlags.Public)
            .Where(type => type.IsSubclassOf(typeof(TUnion)) && !type.IsAbstract)
            .Select(type => (string)typeof(TUnion)
                .GetProperty("Discriminator")!
                .GetValue(RuntimeHelpers.GetUninitializedObject(type))!);

    private static void ShouldDeclare(IEnumerable<string> states, IEnumerable<string> causes)
    {
        foreach (string state in states)
        {
            DeclaredTransitionCauses.CausesByState[state].ShouldBe(
                DeclaredTransitionCauses.CausesByState[state].Union(causes),
                ignoreOrder: true,
                $"{state} misses a declared cause");
        }
    }

    [Fact]
    public void DeclaresEveryChecksPendingReason() =>
        ShouldDeclare(["checks_pending"], DiscriminatorsOf<ChecksPendingReason>());

    [Fact]
    public void DeclaresEveryRebasePendingReason() =>
        ShouldDeclare(["rebase_pending"], DiscriminatorsOf<RebasePendingReason>());

    [Fact]
    public void DeclaresEveryChecksOutcome() => ShouldDeclare(ChecksOutcomeStates, DiscriminatorsOf<ChecksOutcome>());

    [Fact]
    public void DeclaresEveryMergeAndReviewOutcome() =>
        ShouldDeclare(["review"], DiscriminatorsOf<MergeOutcome>().Concat(DiscriminatorsOf<ReviewOutcome>()));

    [Fact]
    public void DeclaresEveryRevisionTrigger() =>
        ShouldDeclare(RevisionTriggerStates, DiscriminatorsOf<RevisionTrigger>());

    [Fact]
    public void DeclaresEveryBranchDivergenceReason() =>
        ShouldDeclare(
            ["branch_diverged"],
            Enum.GetValues<BranchDivergenceReason>().Select(BranchDivergenceReasonTokens.ToToken));

    [Fact]
    public void DeclaresEveryFailureCategory() =>
        ShouldDeclare(
            FailureStates,
            typeof(FailureCategory)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.FieldType == typeof(FailureCategory))
                .Select(field => ((FailureCategory)field.GetValue(null)!).Value));

    [Fact]
    public void DeclaresCausesOnlyForKnownStates() =>
        DeclaredTransitionCauses.CausesByState.Keys.ShouldBeSubsetOf(DeclaredTransitionCauses.States);
}
