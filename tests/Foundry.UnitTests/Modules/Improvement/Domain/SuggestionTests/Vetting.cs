using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Domain.Vetting;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionTests;

public sealed class Vetting
{
    private static readonly DateTimeOffset VettingAt = RaisedAt.AddHours(1);
    private static readonly DateTimeOffset VerdictAt = RaisedAt.AddHours(2);
    private static readonly Guid VettingRun = Guid.Parse("0196f0a2-0000-7000-8000-00000000000a");
    private static readonly MonitoredRepositoryId RepositoryA = MonitoredRepositoryId.New();
    private static readonly MonitoredRepositoryId RepositoryB = MonitoredRepositoryId.New();

    private static Suggestion RaiseInVetting(MetricEntry? entry = null)
    {
        Suggestion suggestion = Raise(entry ?? Entry("e1"));
        suggestion.EnterVetting(VettingAt, "routed through vetting", workerRunId: null).ShouldBeTrue();
        suggestion.ClearIntegrationEvents();
        return suggestion;
    }

    // A Foundry-wide suggestion citing one entry from each given repository, entered into vetting.
    private static Suggestion RaiseCitingRepositories(params MonitoredRepositoryId?[] repositories)
    {
        MetricEntry[] entries = [.. repositories.Select((repository, i) => Entry($"e{i + 1}", repositoryId: repository))];
        Suggestion suggestion = TakeIn(
                ImprovementRole.Retrospective,
                Proposing(Proposal(entryIds: [.. entries.Select(e => e.Id.Value)])),
                entries)
            .Raised.ShouldHaveSingleItem();
        suggestion.EnterVetting(VettingAt, "routed through vetting", workerRunId: null).ShouldBeTrue();
        suggestion.ClearIntegrationEvents();
        return suggestion;
    }

    private static Guid CurrentVetting(Suggestion suggestion) => suggestion.CurrentVettingId.ShouldNotBeNull();

    private static VettingVerdict Verdict(string verdict, string reason = "The premise holds.", SuggestionVettingRework? reworked = null) =>
        VettingVerdict.Parse(verdict, reason, reworked).ShouldBeOfType<Result<VettingVerdict>.Success>().Value;

    private static VettingVerdict Rework(string target = SuggestionVettingTargets.Foundry, params string[] evidence) =>
        Verdict(
            SuggestionVettingVerdicts.Rework,
            "Only the second half holds.",
            new SuggestionVettingRework(
                "Reworked title",
                "Reworked summary",
                "Reworked change",
                ["Reworked criterion"],
                target,
                evidence));

    [Fact]
    public void TheVettingStateHasTheTokenVetting()
    {
        // Act
        string token = SuggestionStateTokens.Table.ToToken(SuggestionState.Vetting);

        // Assert
        token.ShouldBe("vetting");
    }

    [Fact]
    public void WhenRaised_KeepsExactlyOneRoundZeroVersionOfTheIntakeText()
    {
        // Act
        Suggestion suggestion = Raise(Entry("e1"));

        // Assert
        SuggestionVersion version = suggestion.Versions.ShouldHaveSingleItem();
        version.ShouldSatisfyAllConditions(
            () => version.Round.ShouldBe(0),
            () => version.Title.ShouldBe(suggestion.Title),
            () => version.Summary.ShouldBe(suggestion.Summary),
            () => version.Change.ShouldBe(suggestion.Change),
            () => version.AcceptanceCriteria.ShouldBe(suggestion.AcceptanceCriteria),
            () => version.VetterReason.ShouldBeNull(),
            () => version.VettingRunId.ShouldBeNull());
    }

    [Fact]
    public void WhenEnteringVetting_RaisesARequestForRoundZero()
    {
        // Arrange
        Suggestion suggestion = Raise(Entry("e1"));

        // Act
        bool entered = suggestion.EnterVetting(VettingAt, "routed through vetting", workerRunId: null);

        // Assert
        SuggestionVettingRequested request = suggestion.IntegrationEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => entered.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Vetting),
            () => request.SuggestionId.ShouldBe(suggestion.Id.Value),
            () => request.VettingId.ShouldBe(CurrentVetting(suggestion)),
            () => request.Round.ShouldBe(0));
    }

    [Fact]
    public void WhenAFilingRequestIsPending_EnteringVettingIsRefused()
    {
        // Arrange
        Suggestion suggestion = Raise(Entry("e1"));
        IssueText text = IssueText.Create("Title", "Body").ShouldBeOfType<Result<IssueText>.Success>().Value;
        suggestion.RequestIssue(text, RepositoryA, VettingAt).IsSuccess.ShouldBeTrue();

        // Act
        bool entered = suggestion.EnterVetting(VettingAt.AddMinutes(1), "routed through vetting", workerRunId: null);

        // Assert
        entered.ShouldBeFalse();
        suggestion.State.ShouldBe(SuggestionState.Open);
    }

    [Fact]
    public void WhenInVetting_AnIssueRequestIsRefused()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        IssueText text = IssueText.Create("Title", "Body").ShouldBeOfType<Result<IssueText>.Success>().Value;

        // Act
        Result result = suggestion.RequestIssue(text, RepositoryA, VerdictAt);

        // Assert
        result.ShouldBeOfType<Result.Failure>().Error.Code.ShouldBe(SuggestionFilingErrors.NotOpenCode);
    }

    [Fact]
    public void WhenTheVerdictHolds_OpensTheSuggestionAndRecordsTheRun()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();

        // Act
        bool applied = suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), VettingRun, Verdict(SuggestionVettingVerdicts.Holds), VerdictAt);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        change.ShouldSatisfyAllConditions(
            () => applied.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Open),
            () => change.From.ShouldBe(SuggestionState.Vetting),
            () => change.WorkerRunId.ShouldBe(VettingRun),
            () => change.Reason.ShouldBe("upheld by vetting: The premise holds."),
            () => suggestion.CurrentVettingId.ShouldBeNull());
    }

    [Fact]
    public void WhenTheVerdictIsRework_StoresTheNextVersionAndRequestsAFreshVetting()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        Guid vettingId = CurrentVetting(suggestion);

        // Act
        bool applied = suggestion.ApplyVettingVerdict(vettingId, VettingRun, Rework(), VerdictAt);

        // Assert
        SuggestionVersion version = suggestion.Versions[^1];
        SuggestionVettingRequested request = suggestion.IntegrationEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
        suggestion.ShouldSatisfyAllConditions(
            () => applied.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Vetting),
            () => suggestion.Versions.Count.ShouldBe(2),
            () => suggestion.Round.ShouldBe(1),
            () => version.Round.ShouldBe(1),
            () => version.Title.Value.ShouldBe("Reworked title"),
            () => version.VetterReason.ShouldBe("Only the second half holds."),
            () => version.VettingRunId.ShouldBe(VettingRun),
            () => suggestion.Title.Value.ShouldBe("Reworked title"),
            () => suggestion.Summary.Value.ShouldBe("Reworked summary"),
            () => suggestion.Change.Value.ShouldBe("Reworked change"),
            () => suggestion.AcceptanceCriteria.Select(c => c.Value).ShouldBe(["Reworked criterion"]),
            () => request.Round.ShouldBe(1),
            () => request.VettingId.ShouldNotBe(vettingId),
            () => suggestion.CurrentVettingId.ShouldBe(request.VettingId));
    }

    [Fact]
    public void WhenAReworkWouldExceedTwoReworks_DismissesWithTheVettersReasonAndRun()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), Guid.NewGuid(), Rework(), VerdictAt).ShouldBeTrue();
        suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), Guid.NewGuid(), Rework(), VerdictAt).ShouldBeTrue();

        // Act
        bool applied = suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), VettingRun, Rework(), VerdictAt.AddHours(1));

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        change.ShouldSatisfyAllConditions(
            () => applied.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Dismissed),
            () => suggestion.Versions.Count.ShouldBe(3),
            () => change.WorkerRunId.ShouldBe(VettingRun),
            () => change.Reason.ShouldBe("dismissed by vetting after 2 reworks: Only the second half holds."));
    }

    [Fact]
    public void WhenTheVerdictIsDismiss_DismissesWithTheVettersReasonAndRun()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();

        // Act
        bool applied = suggestion.ApplyVettingVerdict(
            CurrentVetting(suggestion),
            VettingRun,
            Verdict(SuggestionVettingVerdicts.Dismiss, "Prepare already fetches origin."),
            VerdictAt);

        // Assert
        SuggestionStateChange change = suggestion.StateHistory[^1];
        change.ShouldSatisfyAllConditions(
            () => applied.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Dismissed),
            () => change.Reason.ShouldBe("Prepare already fetches origin."),
            () => change.WorkerRunId.ShouldBe(VettingRun));
    }

    [Fact]
    public void WhenAVerdictIsForAnEarlierRequest_ItIsIgnored()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        Guid earlier = CurrentVetting(suggestion);
        suggestion.RetryVetting().ShouldBeTrue();

        // Act
        bool applied = suggestion.ApplyVettingVerdict(earlier, VettingRun, Verdict(SuggestionVettingVerdicts.Holds), VerdictAt);

        // Assert
        applied.ShouldBeFalse();
        suggestion.State.ShouldBe(SuggestionState.Vetting);
    }

    [Fact]
    public void WhenAReworkTargetsTheRepositoryAndItsEvidenceHasOne_TheTargetBecomesThatRepository()
    {
        // Arrange
        Suggestion suggestion = RaiseCitingRepositories(RepositoryA, null);

        // Act
        suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), VettingRun, Rework(SuggestionVettingTargets.Repository), VerdictAt);

        // Assert
        suggestion.TargetRepositoryId.ShouldBe(RepositoryA);
        suggestion.Versions[^1].TargetRepositoryId.ShouldBe(RepositoryA);
    }

    [Fact]
    public void WhenAReworkTargetsTheRepositoryAndItsEvidenceHasSeveral_TheTargetIsUnchanged()
    {
        // Arrange
        Suggestion suggestion = RaiseCitingRepositories(RepositoryA, RepositoryB);

        // Act
        suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), VettingRun, Rework(SuggestionVettingTargets.Repository), VerdictAt);

        // Assert
        suggestion.TargetRepositoryId.ShouldBeNull();
    }

    [Fact]
    public void WhenAReworkCitesASubsetOfTheEvidence_OnlyThoseEntriesResolveTheRepository()
    {
        // Arrange
        Suggestion suggestion = RaiseCitingRepositories(RepositoryA, RepositoryB);

        // Act
        suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), VettingRun, Rework(SuggestionVettingTargets.Repository, "e2"), VerdictAt);

        // Assert
        suggestion.TargetRepositoryId.ShouldBe(RepositoryB);
    }

    [Fact]
    public void WhenAReworkTargetsFoundry_TheRepositoryIsCleared()
    {
        // Arrange
        Suggestion suggestion = Raise(Entry("e1", repositoryId: RepositoryA), target: RepositoryA);
        suggestion.EnterVetting(VettingAt, "routed through vetting", workerRunId: null).ShouldBeTrue();

        // Act
        suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), VettingRun, Rework(SuggestionVettingTargets.Foundry), VerdictAt);

        // Assert
        suggestion.TargetRepositoryId.ShouldBeNull();
    }

    [Fact]
    public void WhenARunFails_SpendsAnAttemptAndRequestsAgain()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        Guid vettingId = CurrentVetting(suggestion);

        // Act
        bool recorded = suggestion.RecordVettingFailed(vettingId, "timeout", "The run timed out.", isHold: false);

        // Assert
        SuggestionVettingRequested request = suggestion.IntegrationEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
        suggestion.ShouldSatisfyAllConditions(
            () => recorded.ShouldBeTrue(),
            () => suggestion.VettingAttempts.ShouldBe(1),
            () => request.VettingId.ShouldNotBe(vettingId),
            () => suggestion.VettingFailureReason.ShouldBeNull());
    }

    [Fact]
    public void WhenAHoldFails_SpendsNoAttemptAndRequestsAgain()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();

        // Act
        bool recorded = suggestion.RecordVettingFailed(CurrentVetting(suggestion), "usage_limit", "The usage limit was reached.", isHold: true);

        // Assert
        recorded.ShouldBeTrue();
        suggestion.VettingAttempts.ShouldBe(0);
        suggestion.IntegrationEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
    }

    [Fact]
    public void WhenTheThirdAttemptFails_StaysInVettingWithTheFailureAndRequestsNothing()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        suggestion.RecordVettingFailed(CurrentVetting(suggestion), "timeout", "first", isHold: false).ShouldBeTrue();
        suggestion.RecordVettingFailed(CurrentVetting(suggestion), "timeout", "second", isHold: false).ShouldBeTrue();
        suggestion.ClearIntegrationEvents();

        // Act
        bool recorded = suggestion.RecordVettingFailed(CurrentVetting(suggestion), "timeout", "third", isHold: false);

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => recorded.ShouldBeTrue(),
            () => suggestion.State.ShouldBe(SuggestionState.Vetting),
            () => suggestion.VettingAttempts.ShouldBe(3),
            () => suggestion.VettingFailureReason.ShouldBe("timeout: third"),
            () => suggestion.CurrentVettingId.ShouldBeNull(),
            () => suggestion.IntegrationEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenRetried_ResetsTheBudgetKeepsTheRoundAndRequestsAgain()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        suggestion.ApplyVettingVerdict(CurrentVetting(suggestion), VettingRun, Rework(), VerdictAt).ShouldBeTrue();
        for (int attempt = 0; attempt < Suggestion.VettingAttemptBudget; attempt++)
        {
            suggestion.RecordVettingFailed(CurrentVetting(suggestion), "timeout", "timed out", isHold: false).ShouldBeTrue();
        }

        suggestion.ClearIntegrationEvents();

        // Act
        bool retried = suggestion.RetryVetting();

        // Assert
        SuggestionVettingRequested request = suggestion.IntegrationEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
        suggestion.ShouldSatisfyAllConditions(
            () => retried.ShouldBeTrue(),
            () => suggestion.VettingAttempts.ShouldBe(0),
            () => suggestion.VettingFailureReason.ShouldBeNull(),
            () => suggestion.Round.ShouldBe(1),
            () => request.Round.ShouldBe(1),
            () => suggestion.CurrentVettingId.ShouldBe(request.VettingId));
    }

    [Fact]
    public void WhenNotInVetting_ARetryIsRefused()
    {
        // Arrange
        Suggestion suggestion = Raise(Entry("e1"));

        // Act
        bool retried = suggestion.RetryVetting();

        // Assert
        retried.ShouldBeFalse();
        suggestion.IntegrationEvents.OfType<SuggestionVettingRequested>().ShouldBeEmpty();
    }

    [Fact]
    public void WhenAPersonDismissesItInVetting_ItIsDismissedWithNoRunAndALateVerdictIsIgnored()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();
        Guid vettingId = CurrentVetting(suggestion);

        // Act
        bool dismissed = suggestion.Dismiss(Text("Not wanted"), VerdictAt);
        bool applied = suggestion.ApplyVettingVerdict(vettingId, VettingRun, Verdict(SuggestionVettingVerdicts.Holds), VerdictAt.AddHours(1));

        // Assert
        suggestion.ShouldSatisfyAllConditions(
            () => dismissed.ShouldBeTrue(),
            () => applied.ShouldBeFalse(),
            () => suggestion.State.ShouldBe(SuggestionState.Dismissed),
            () => suggestion.StateHistory[^1].WorkerRunId.ShouldBeNull());
    }

    [Fact]
    public void WhenCitedInVetting_RecordsASighting()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();

        // Act
        CitationOutcome outcome = suggestion.Cite(
            ImprovementRole.Postmortem,
            Guid.NewGuid(),
            [EvidenceSnapshot.Of(Entry("e1", runIds: [Guid.NewGuid()]), SuggestionTarget.Foundry)],
            reRaiseReason: null,
            new Dictionary<Guid, DateTimeOffset>(),
            VerdictAt);

        // Assert
        outcome.ShouldBe(CitationOutcome.Counted);
        suggestion.State.ShouldBe(SuggestionState.Vetting);
        suggestion.Sightings.Count.ShouldBe(2);
    }

    [Fact]
    public void WhenInVetting_WithdrawChangesNothing()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();

        // Act
        bool withdrawn = suggestion.Withdraw(new Withdrawal.Superseded(SuggestionId.New()), VerdictAt, RoleRunId);

        // Assert
        withdrawn.ShouldBeFalse();
        suggestion.State.ShouldBe(SuggestionState.Vetting);
    }

    [Fact]
    public void WhenInVetting_AnUncitedRetrospectiveCountsNothing()
    {
        // Arrange
        Suggestion suggestion = RaiseInVetting();

        // Act
        bool stale = suggestion.CountUncitedRetrospective(VerdictAt, RoleRunId);

        // Assert
        stale.ShouldBeFalse();
        suggestion.UncitedRetrospectiveVerdicts.ShouldBe(0);
    }
}
