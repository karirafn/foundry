using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.SuggestionIntakeTests;

public sealed class NewSuggestions
{
    private static readonly MetricEntry E1 = Entry("e1");
    private static readonly MetricEntry E2 = Entry("e2");
    private static readonly MetricEntry E3 = Entry("e3");

    [Fact]
    public void WhenAProposalIsValid_RaisesASuggestionInVettingWithOneSighting()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal()), [E1]);

        // Assert
        Suggestion raised = result.Raised.ShouldHaveSingleItem();
        raised.ShouldSatisfyAllConditions(
            () => raised.State.ShouldBe(SuggestionState.Vetting),
            () => raised.SightingCount.ShouldBe(1),
            () => raised.Title.Value.ShouldBe("Name the test command in the issue template"),
            () => result.Drops.ShouldBeEmpty());
    }

    [Fact]
    public void WhenRaised_TheSightingKeepsASnapshotOfTheCitedEntries()
    {
        // Arrange
        Guid runId = Guid.NewGuid();
        MetricEntry entry = Entry("e1", [runId], value: 7m, denominator: 40m);

        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal()), [entry]);

        // Assert
        EvidenceSnapshot snapshot = result.Raised.ShouldHaveSingleItem().Sightings.ShouldHaveSingleItem().Evidence.ShouldHaveSingleItem();
        snapshot.ShouldSatisfyAllConditions(
            () => snapshot.EntryId.ShouldBe("e1"),
            () => snapshot.Value.ShouldBe(7m),
            () => snapshot.Denominator.ShouldBe(40m),
            () => snapshot.RunIds.ShouldBe([runId]));
    }

    [Fact]
    public void WhenRaised_TheSightingRecordsTheRoleRunThatRaisedIt()
    {
        // Arrange
        Guid roleRun = Guid.NewGuid();

        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal()), [E1], workerRunId: roleRun);

        // Assert
        result.Raised.ShouldHaveSingleItem().Sightings.ShouldHaveSingleItem().WorkerRunId.ShouldBe(roleRun);
    }

    [Fact]
    public void WhenRaised_TheStateHistoryRecordsTheRaise()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Retrospective, Proposing(Proposal()), [E1]);

        // Assert
        SuggestionStateChange change = result.Raised.ShouldHaveSingleItem().StateHistory.ShouldHaveSingleItem();
        change.ShouldSatisfyAllConditions(
            () => change.From.ShouldBeNull(),
            () => change.To.ShouldBe(SuggestionState.Vetting),
            () => change.ChangedAt.ShouldBe(RaisedAt),
            () => change.Reason.ShouldBe("raised by retrospective"),
            () => change.WorkerRunId.ShouldBe(RoleRunId));
    }

    [Fact]
    public void WhenRaised_RequestsVettingOfRoundZero()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal()), [E1]);

        // Assert
        Suggestion raised = result.Raised.ShouldHaveSingleItem();
        SuggestionVettingRequested request = raised.IntegrationEvents.OfType<SuggestionVettingRequested>().ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => request.SuggestionId.ShouldBe(raised.Id.Value),
            () => request.VettingId.ShouldBe(raised.CurrentVettingId.ShouldNotBeNull()),
            () => request.Round.ShouldBe(0));
    }

    [Fact]
    public void WhenAProposalCitesAnEntryNotSupplied_DropsItAsUnknownEntry()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal(entryIds: ["e1", "e9"])), [E1]);

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().ShouldBe(new IntakeDrop(IntakeDropReason.UnknownEntry, "proposal 1", "e9"));
    }

    [Fact]
    public void WhenAProposalFailsTheSchema_DropsItAsSchemaInvalidWithTheField()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal() with { Effort = "XL" }), [E1]);

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().ShouldBe(new IntakeDrop(IntakeDropReason.SchemaInvalid, "proposal 1", "effort"));
    }

    [Fact]
    public void WhenAProposalHasBenefitBelowThree_DropsItAsBenefitBelowMinimum()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal(benefit: 2)), [E1]);

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.BenefitBelowMinimum);
    }

    [Fact]
    public void WhenAPostmortemProposesTwo_KeepsTheHigherBenefit()
    {
        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            Proposing(Proposal(benefit: 3, title: "lower"), Proposal(benefit: 4, title: "higher")),
            [E1]);

        // Assert
        result.Raised.ShouldHaveSingleItem().Title.Value.ShouldBe("higher");
        result.Drops.ShouldHaveSingleItem().ShouldBe(new IntakeDrop(IntakeDropReason.OverLimit, "proposal 1", "limit 1"));
    }

    [Fact]
    public void WhenAPostmortemProposesTwoOfEqualBenefit_KeepsTheOneCitingMoreEntries()
    {
        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            Proposing(Proposal(entryIds: ["e1"], title: "fewer"), Proposal(entryIds: ["e1", "e2"], title: "more")),
            [E1, E2]);

        // Assert
        result.Raised.ShouldHaveSingleItem().Title.Value.ShouldBe("more");
    }

    [Fact]
    public void WhenAPostmortemProposesTwoEqualOnes_KeepsTheFirstInVerdictOrder()
    {
        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            Proposing(Proposal(title: "first"), Proposal(title: "second")),
            [E1]);

        // Assert
        result.Raised.ShouldHaveSingleItem().Title.Value.ShouldBe("first");
    }

    [Fact]
    public void WhenARetrospectiveProposesEight_DropsTheTwoBelowMinimumAndKeepsTheFiveBest()
    {
        // Arrange
        SuggestionProposal[] proposals =
        [
            Proposal(5, ["e1"], title: "5a"),
            Proposal(5, ["e1"], title: "5b"),
            Proposal(4, ["e1"], title: "4a"),
            Proposal(4, ["e1"], title: "4b"),
            Proposal(3, ["e1"], title: "3-one-entry"),
            Proposal(3, ["e1", "e2", "e3"], title: "3-three-entries"),
            Proposal(2, ["e1"], title: "2a"),
            Proposal(2, ["e1"], title: "2b"),
        ];

        // Act
        IntakeResult result = TakeIn(ImprovementRole.Retrospective, Proposing(proposals), [E1, E2, E3]);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.Raised.Select(s => s.Title.Value).ShouldBe(["5a", "5b", "4a", "4b", "3-three-entries"]),
            () => result.Drops.Select(d => (d.Reason, d.Subject)).ShouldBe(
            [
                (IntakeDropReason.BenefitBelowMinimum, "proposal 7"),
                (IntakeDropReason.BenefitBelowMinimum, "proposal 8"),
                (IntakeDropReason.OverLimit, "proposal 5"),
            ]));
    }

    [Fact]
    public void WhenARepositorySuggestionCitesAnotherRepositorysEntry_DropsItAsForeignRepositoryEntry()
    {
        // Arrange
        MonitoredRepositoryId target = MonitoredRepositoryId.New();
        MetricEntry foreign = Entry("e1", repositoryId: MonitoredRepositoryId.New());

        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal(target: target)), [foreign]);

        // Assert
        result.Raised.ShouldBeEmpty();
        result.Drops.ShouldHaveSingleItem().ShouldBe(new IntakeDrop(IntakeDropReason.ForeignRepositoryEntry, "proposal 1", "e1"));
    }

    [Fact]
    public void WhenARepositorySuggestionCitesItsOwnRepositorysEntry_KeepsIt()
    {
        // Arrange
        MonitoredRepositoryId target = MonitoredRepositoryId.New();
        MetricEntry own = Entry("e1", repositoryId: target);

        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal(target: target)), [own]);

        // Assert
        result.Raised.ShouldHaveSingleItem().Target.RepositoryId.ShouldBe(target);
    }

    [Fact]
    public void WhenAFoundrySuggestionCitesARepositoryEntry_KeepsItMarkedRepositoryScoped()
    {
        // Arrange
        MetricEntry scoped = Entry("e1", repositoryId: MonitoredRepositoryId.New());

        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal()), [scoped, E2]);

        // Assert
        result.Raised.ShouldHaveSingleItem().Sightings.ShouldHaveSingleItem().Evidence.ShouldHaveSingleItem()
            .RepositoryScoped.ShouldBeTrue();
    }

    [Fact]
    public void WhenAFoundrySuggestionCitesAnEntryOfNoRepository_DoesNotMarkItRepositoryScoped()
    {
        // Act
        IntakeResult result = TakeIn(ImprovementRole.Postmortem, Proposing(Proposal()), [E1]);

        // Assert
        result.Raised.ShouldHaveSingleItem().Sightings.ShouldHaveSingleItem().Evidence.ShouldHaveSingleItem()
            .RepositoryScoped.ShouldBeFalse();
    }

    [Fact]
    public void WhenAPostmortemProposesOneAndCitesAGivenSuggestion_KeepsTheCitationAndDropsTheProposalAsOverLimit()
    {
        // Arrange
        Suggestion cited = RaiseOpen(E1);

        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            new ImprovementVerdict([Proposal()], [new SuggestionCitation(cited.Id.Value, ["e1"], null)], []),
            [E1],
            stored: [cited],
            workerRunId: Guid.NewGuid());

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.Raised.ShouldBeEmpty(),
            () => result.CitationsKept.ShouldBe(1),
            () => result.Drops.ShouldHaveSingleItem().ShouldBe(new IntakeDrop(IntakeDropReason.OverLimit, "proposal 1", "limit 1")));
    }

    [Fact]
    public void WhenAPostmortemProposesOneAndItsCitationIsDropped_StillDropsTheProposalAsOverLimit()
    {
        // Arrange
        Guid unknown = Guid.NewGuid();

        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Postmortem,
            new ImprovementVerdict([Proposal()], [new SuggestionCitation(unknown, ["e1"], null)], []),
            [E1]);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.Raised.ShouldBeEmpty(),
            () => result.Drops.Select(d => d.Reason).ShouldBe([IntakeDropReason.UnknownSuggestionId, IntakeDropReason.OverLimit]));
    }

    [Fact]
    public void WhenARetrospectiveProposesOneAndCitesAGivenSuggestion_RaisesTheProposal()
    {
        // Arrange
        Suggestion cited = RaiseOpen(E1);

        // Act
        IntakeResult result = TakeIn(
            ImprovementRole.Retrospective,
            new ImprovementVerdict([Proposal(title: "new")], [new SuggestionCitation(cited.Id.Value, ["e1"], null)], []),
            [E1],
            stored: [cited]);

        // Assert
        result.Raised.ShouldHaveSingleItem().Title.Value.ShouldBe("new");
    }
}
