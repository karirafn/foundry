using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.AuditOutputParserTests;

// The lines mirror workers/publisher/publisher.sh's audit mode, as its bats cases capture them.
public sealed class Parse
{
    private static readonly CommitSha Commit = CommitSha.From("abababababababababababababababababababab");

    [Fact]
    public void WhenTheSourceIsReady_ReadsEveryPath()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(
            0,
            "FOUNDRY_SOURCE_PATH src/A.cs\nFOUNDRY_SOURCE_PATH a b.md\nFOUNDRY_SOURCE_READY\nFOUNDRY_AUDIT_READY\n",
            Commit);

        // Assert
        AuditPrepareOutcome.Prepared prepared = outcome.ShouldBeOfType<AuditPrepareOutcome.Prepared>();
        prepared.Source.ShouldNotBeNull().Paths.ShouldBe(["src/A.cs", "a b.md"]);
        prepared.Source.Commit.ShouldBe(Commit.Value);
    }

    [Fact]
    public void WhenTheCommitIsNotOnTheRemote_PreparesWithoutSource()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(
            0,
            "FOUNDRY_SOURCE_UNAVAILABLE commit_not_on_remote\nFOUNDRY_AUDIT_READY\n",
            Commit);

        // Assert
        AuditPrepareOutcome.Prepared prepared = outcome.ShouldBeOfType<AuditPrepareOutcome.Prepared>();
        prepared.Source.ShouldBeNull();
        prepared.CommitNotOnRemote.ShouldBeTrue();
    }

    [Fact]
    public void WhenNoSourceWasAskedFor_PreparesTheInputOnly()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(0, "FOUNDRY_AUDIT_READY\n", requestedCommit: null);

        // Assert
        outcome.ShouldBe(new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: false));
    }

    [Fact]
    public void WhenASourceWasAskedForButOnlyTheInputIsReady_Fails()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(0, "FOUNDRY_AUDIT_READY\n", Commit);

        // Assert
        outcome.ShouldBeOfType<AuditPrepareOutcome.Failed>();
    }

    [Fact]
    public void WhenThePublisherFailedUnreachable_ReadsTheReasonAsPrepareDoes()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(
            1,
            "FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: timeout\n",
            Commit);

        // Assert
        outcome.ShouldBeOfType<AuditPrepareOutcome.Failed>().Reason.ShouldBeOfType<FailureReason.ProviderUnreachable>();
    }
}
