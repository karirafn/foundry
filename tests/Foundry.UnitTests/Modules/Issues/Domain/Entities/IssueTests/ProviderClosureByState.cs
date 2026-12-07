using System.Reflection;

using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.IssueTests;

/// <summary>
/// Every state type declares its Issue Closed Reaction. A state type with no row here fails
/// <see cref="WhenEveryRegisteredStateTypeIsListed_EachHasARow"/>.
/// </summary>
public sealed class ProviderClosureByState
{
    private const string Complete = "Complete";
    private const string Rest = "Rest";
    private const string Preserve = "Preserve";

    private static readonly DateTimeOffset ClosedAt = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    // state → (build, declared reaction, whether completion also raises IssueClosedWithUnpublishedRun)
    private static readonly IReadOnlyDictionary<string, (Func<Issue> Build, string Reaction, bool UnpublishedRun)> Rows =
        new Dictionary<string, (Func<Issue>, string, bool)>
        {
            ["review"] = (() => new IssueBuilder().Review(), Complete, false),
            ["checks_pending"] = (() => new IssueBuilder().ChecksPending(), Complete, false),
            ["rebase_pending"] = (() => new IssueBuilder().RebasePending(), Complete, false),
            ["merge_pending"] = (() => new IssueBuilder().MergePending(), Complete, false),
            ["review_queued"] = (() => new IssueBuilder().ReviewQueued(), Complete, false),
            ["review_in_progress"] = (() => new IssueBuilder().ReviewInProgress(), Complete, false),
            ["review_failed"] = (() => new IssueBuilder().ReviewFailed(), Complete, false),
            ["awaiting_input (revision)"] = (() => new IssueBuilder().AwaitingInput(), Complete, false),
            ["awaiting_input (continuation)"] = (() => new IssueBuilder().AwaitingInputWithoutPullRequest(branchHasCommits: true), Complete, false),
            ["awaiting_input (fresh)"] = (() => new IssueBuilder().AwaitingInputWithoutPullRequest(branchHasCommits: false), Complete, false),
            ["awaiting_input (retriage)"] = (() => new IssueBuilder().AwaitingInputFromTriage(IssueKind.Feature), Complete, false),
            ["publish_blocked"] = (() => new IssueBuilder().PublishBlocked(), Complete, true),
            ["publish_failed"] = (() => new IssueBuilder().PublishFailed(), Complete, true),
            ["detected"] = (() => new IssueBuilder().Detected(), Rest, false),
            ["queued"] = (() => new IssueBuilder().FreshQueued(), Rest, false),
            ["triage_queued"] = (() => new IssueBuilder().TriageQueued(), Rest, false),
            ["revision_queued"] = (() => new IssueBuilder().RevisionQueued(), Rest, false),
            ["continuation_queued"] = (() => new IssueBuilder().ContinuationQueued(), Rest, false),
            ["blocked"] = (() => new IssueBuilder().Blocked([2]), Rest, false),
            ["triage_blocked"] = (() => new IssueBuilder().TriageBlocked([2]), Rest, false),
            ["revision_blocked"] = (() => new IssueBuilder().RevisionBlocked([2]), Rest, false),
            ["continuation_blocked"] = (() => new IssueBuilder().ContinuationBlocked([2]), Rest, false),
            ["failed"] = (() => new IssueBuilder().Failed(), Rest, false),
            ["triage_failed"] = (() => new IssueBuilder().TriageFailed(), Rest, false),
            ["continuable_failed"] = (() => new IssueBuilder().ContinuableFailed(), Rest, false),
            ["revision_failed"] = (() => new IssueBuilder().RevisionFailed(), Rest, false),
            ["branch_diverged"] = (() => new IssueBuilder().BranchDiverged(), Rest, false),
            ["unchanged"] = (() => new IssueBuilder().Unchanged(), Rest, false),
            ["in_progress"] = (() => new IssueBuilder().InProgress(), Preserve, false),
            ["triage_in_progress"] = (() => new IssueBuilder().TriageInProgress(), Preserve, false),
            ["revision_in_progress"] = (() => new IssueBuilder().RevisionInProgress(), Preserve, false),
            ["completed"] = (() => new IssueBuilder().Completed(), Preserve, false),
        };

    public static TheoryData<string> States => new(Rows.Keys);

    public static TheoryData<string, bool> CompletingStatesByMerge => new(
        Rows.Where(row => row.Value.Reaction == Complete)
            .SelectMany(row => new[] { (row.Key, true), (row.Key, false) }));

    public static TheoryData<string> CompletingStates => new(
        Rows.Where(row => row.Value.Reaction == Complete).Select(row => row.Key));

    public static TheoryData<string> NonCompletingStates => new(
        Rows.Where(row => row.Value.Reaction != Complete).Select(row => row.Key));

    [Theory]
    [MemberData(nameof(States))]
    public void WhenAsked_TheStateDeclaresItsReaction(string state)
    {
        // Arrange
        Issue issue = Rows[state].Build();

        // Act
        string reaction = CaseOf(issue.IssueClosedReaction);

        // Assert
        reaction.ShouldBe(Rows[state].Reaction);
    }

    [Theory]
    [MemberData(nameof(CompletingStatesByMerge))]
    public void WhenTheProviderIssueClosesOnACompletingState_CompletesCarryingWhetherThePullRequestMerged(
        string state,
        bool pullRequestMerged)
    {
        // Arrange
        Issue issue = Rows[state].Build();

        // Act
        CompletedIssue? completed = issue.ReactToProviderIssueClosed(pullRequestMerged, ClosedAt);

        // Assert
        completed.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => completed.Id.ShouldBe(issue.Id),
            () => completed.CompletedAt.ShouldBe(ClosedAt),
            () => completed.PullRequestMerged.ShouldBe(pullRequestMerged));
    }

    [Theory]
    [MemberData(nameof(CompletingStates))]
    public void WhenTheProviderIssueClosesOnACompletingState_RaisesIssueCompletedAndAnyUnpublishedRunDiscard(string state)
    {
        // Arrange
        Issue issue = Rows[state].Build();
        issue.ClearDomainEvents();

        // Act
        issue.ReactToProviderIssueClosed(pullRequestMerged: false, ClosedAt);

        // Assert
        issue.ShouldSatisfyAllConditions(
            () => issue.DomainEvents.OfType<IssueCompleted>().ShouldHaveSingleItem().IssueId.ShouldBe(issue.Id),
            () => issue.DomainEvents.OfType<IssueClosedWithUnpublishedRun>().Count().ShouldBe(Rows[state].UnpublishedRun ? 1 : 0),
            () => issue.DomainEvents.Count.ShouldBe(Rows[state].UnpublishedRun ? 2 : 1));
    }

    [Theory]
    [MemberData(nameof(NonCompletingStates))]
    public void WhenTheProviderIssueClosesOnAStateThatDoesNotComplete_ReturnsNullAndRaisesNothing(string state)
    {
        // Arrange
        Issue issue = Rows[state].Build();
        issue.ClearDomainEvents();

        // Act
        CompletedIssue? completed = issue.ReactToProviderIssueClosed(pullRequestMerged: true, ClosedAt);

        // Assert
        issue.ShouldSatisfyAllConditions(
            () => completed.ShouldBeNull(),
            () => issue.DomainEvents.ShouldBeEmpty());
    }

    [Theory]
    [MemberData(nameof(States))]
    public void WhenAskedWhetherItRests_OnlyAStateThatDeclaresRestDoes(string state)
    {
        // Arrange
        Issue issue = Rows[state].Build();

        // Act
        bool resting = issue.IsRestingState();

        // Assert
        resting.ShouldBe(Rows[state].Reaction == Rest);
    }

    [Fact]
    public void WhenEveryRegisteredStateTypeIsListed_EachHasARow()
    {
        // Arrange
        IReadOnlyList<Type> registered = RegisteredStateTypes();

        // Act
        IReadOnlyList<Type> covered = Rows.Values.Select(row => row.Build().GetType()).Distinct().ToList();

        // Assert
        registered.Except(covered).ShouldBeEmpty();
    }

    [Fact]
    public void WhenAnyBuilderVariantIsBuilt_ItDeclaresTheSameReactionAsItsStateTypesRegistryInstance()
    {
        // Arrange
        IReadOnlyList<(string Variant, Issue Issue)> built = EveryBuilderVariant();

        // Act
        IReadOnlyList<string> mismatches = built
            .Where(b => CaseOf(b.Issue.IssueClosedReaction) != CaseOf(RegistryInstanceOf(b.Issue.GetType()).IssueClosedReaction))
            .Select(b => $"{b.Variant} → {CaseOf(b.Issue.IssueClosedReaction)}")
            .ToList();

        // Assert
        built.Select(b => b.Issue.GetType()).Distinct().Count().ShouldBe(RegisteredStateTypes().Count);
        mismatches.ShouldBeEmpty(
            "An Issue Closed Reaction must be the same for every instance of a state type and must not read instance " +
            "fields: IssueStateRegistry.Resting asks one field-less instance per type, and that set is the SQL behind " +
            "the hard delete of an untracked issue.");
    }

    private static string CaseOf(IssueClosedReaction reaction) => reaction switch
    {
        IssueClosedReaction.Complete => Complete,
        IssueClosedReaction.Rest => Rest,
        IssueClosedReaction.Preserve => Preserve,
        _ => throw new ArgumentOutOfRangeException(nameof(reaction), reaction, null),
    };

    private static IReadOnlyList<Type> RegisteredStateTypes() =>
        IssueStateRegistry.Active
            .Concat(IssueStateRegistry.Resolved)
            .Select(name => IssueStateRegistry.GetEntityType(name)!)
            .ToList();

    // The same construction IssueStateRegistry.Resting uses.
    private static Issue RegistryInstanceOf(Type stateType) =>
        (Issue)Activator.CreateInstance(stateType, nonPublic: true)!;

    // Every public IssueBuilder method that builds a state, called with every listed value of each parameter, so a new
    // builder variant is covered without editing this test. A parameter type with no listed values fails the test.
    private static IReadOnlyList<(string Variant, Issue Issue)> EveryBuilderVariant()
    {
        IEnumerable<MethodInfo> builders = typeof(IssueBuilder)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.ReturnType.IsSubclassOf(typeof(Issue)));

        List<(string, Issue)> built = [];
        foreach (MethodInfo method in builders)
        {
            foreach (object?[] arguments in ArgumentCombinations(method.GetParameters()))
            {
                Issue issue = (Issue)method.Invoke(new IssueBuilder(), arguments)!;
                built.Add(($"{method.Name}({string.Join(", ", arguments)})", issue));
            }
        }

        return built;
    }

    private static IEnumerable<object?[]> ArgumentCombinations(ParameterInfo[] parameters)
    {
        IEnumerable<object?[]> combinations = [[]];
        foreach (ParameterInfo parameter in parameters)
        {
            IReadOnlyList<object?> values = ValuesFor(parameter);
            combinations = combinations.SelectMany(prefix => values.Select(value => prefix.Append(value).ToArray()));
        }

        return combinations;
    }

    private static IReadOnlyList<object?> ValuesFor(ParameterInfo parameter)
    {
        Type type = parameter.ParameterType;
        if (type == typeof(bool))
        {
            return [true, false];
        }

        if (type.IsEnum)
        {
            return Enum.GetValues(type).Cast<object?>().ToList();
        }

        if (parameter.HasDefaultValue)
        {
            return [parameter.DefaultValue];
        }

        if (type == typeof(IssueKind))
        {
            return [IssueKind.Feature, IssueKind.Bug, IssueKind.Refactor, IssueKind.Documentation];
        }

        if (type == typeof(IReadOnlyList<int>))
        {
            return [new List<int> { 2 }];
        }

        if (type == typeof(int))
        {
            return [1];
        }

        if (type == typeof(DateTimeOffset))
        {
            return [ClosedAt];
        }

        if (type == typeof(TriageVerdict.Blocked))
        {
            return [new TriageVerdict.Blocked(IssueKind.Feature, [new TriageBlocker(3, "Needs the retry queue.")], ClosedAt)];
        }

        throw new NotSupportedException(
            $"List values for {type.Name} {parameter.Name} so every IssueBuilder variant is built.");
    }
}
