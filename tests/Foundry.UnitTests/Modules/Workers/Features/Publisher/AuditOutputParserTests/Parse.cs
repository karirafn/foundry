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
            Commit,
            targetRequested: false);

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
            Commit,
            targetRequested: false);

        // Assert
        AuditPrepareOutcome.Prepared prepared = outcome.ShouldBeOfType<AuditPrepareOutcome.Prepared>();
        prepared.Source.ShouldBeNull();
        prepared.CommitNotOnRemote.ShouldBeTrue();
    }

    [Fact]
    public void WhenNoSourceWasAskedFor_PreparesTheInputOnly()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(0, "FOUNDRY_AUDIT_READY\n", requestedCommit: null, targetRequested: false);

        // Assert
        outcome.ShouldBe(new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: false, Target: null));
    }

    [Fact]
    public void WhenASourceWasAskedForButOnlyTheInputIsReady_Fails()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(0, "FOUNDRY_AUDIT_READY\n", Commit, targetRequested: false);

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
            Commit,
            targetRequested: false);

        // Assert
        outcome.ShouldBeOfType<AuditPrepareOutcome.Failed>().Reason.ShouldBeOfType<FailureReason.ProviderUnreachable>();
    }

    [Fact]
    public void WhenNonZeroWithAnExecFailureLine_NamesTheAuditInputAndIncludesTheLine()
    {
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(255, "exec /usr/local/bin/publisher.sh: argument list too long\n", Commit, targetRequested: false);

        outcome.ShouldBe(new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(
            "The Publisher exited with code 255 before preparing the audit input: exec /usr/local/bin/publisher.sh: argument list too long")));
    }

    [Fact]
    public void WhenNonZeroWithNoLog_KeepsTheExitCodeWording()
    {
        AuditOutputParser.Parse(137, null, Commit, targetRequested: false).ShouldBe(new AuditPrepareOutcome.Failed(
            new FailureReason.ContainerError("The Publisher exited with code 137 before preparing the audit input.")));
    }

    [Fact]
    public void WhenNonZeroAndTheLastLineHoldsAToken_DoesNotLeakTheToken()
    {
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        AuditPrepareOutcome outcome = AuditOutputParser.Parse(1, $"boom {token}\n", Commit, targetRequested: false);

        outcome.ShouldBeOfType<AuditPrepareOutcome.Failed>().Reason.Summary.ShouldNotContain(token);
    }

    [Fact]
    public void WhenTheTargetIsReady_ReadsEveryTargetPath()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(
            0,
            "FOUNDRY_TARGET_PATH README.md\nFOUNDRY_TARGET_PATH lib/x y.txt\nFOUNDRY_TARGET_READY\nFOUNDRY_AUDIT_READY\n",
            requestedCommit: null,
            targetRequested: true);

        // Assert
        AuditPrepareOutcome.Prepared prepared = outcome.ShouldBeOfType<AuditPrepareOutcome.Prepared>();
        prepared.Source.ShouldBeNull();
        prepared.Target.ShouldBeOfType<AuditTarget.Bundled>().Paths.ShouldBe(["README.md", "lib/x y.txt"]);
    }

    [Fact]
    public void WhenTheTargetHasNoDefaultBranch_ReadsTheUnavailableReason()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(
            0,
            "FOUNDRY_TARGET_UNAVAILABLE no_default_branch\nFOUNDRY_AUDIT_READY\n",
            requestedCommit: null,
            targetRequested: true);

        // Assert
        outcome.ShouldBe(new AuditPrepareOutcome.Prepared(
            Source: null,
            CommitNotOnRemote: false,
            new AuditTarget.Unavailable("no_default_branch")));
    }

    [Fact]
    public void WhenSourceAndTargetAreReady_ReadsBothBlocks()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(
            0,
            "FOUNDRY_SOURCE_PATH src/A.cs\nFOUNDRY_SOURCE_READY\nFOUNDRY_TARGET_PATH lib/B.cs\nFOUNDRY_TARGET_READY\nFOUNDRY_AUDIT_READY\n",
            Commit,
            targetRequested: true);

        // Assert
        AuditPrepareOutcome.Prepared prepared = outcome.ShouldBeOfType<AuditPrepareOutcome.Prepared>();
        prepared.Source.ShouldNotBeNull().Paths.ShouldBe(["src/A.cs"]);
        prepared.Target.ShouldBeOfType<AuditTarget.Bundled>().Paths.ShouldBe(["lib/B.cs"]);
    }

    [Fact]
    public void WhenTheSourceIsUnavailableAndTheTargetReady_ReadsBoth()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(
            0,
            "FOUNDRY_SOURCE_UNAVAILABLE commit_not_on_remote\nFOUNDRY_TARGET_PATH lib/B.cs\nFOUNDRY_TARGET_READY\nFOUNDRY_AUDIT_READY\n",
            Commit,
            targetRequested: true);

        // Assert
        AuditPrepareOutcome.Prepared prepared = outcome.ShouldBeOfType<AuditPrepareOutcome.Prepared>();
        prepared.CommitNotOnRemote.ShouldBeTrue();
        prepared.Target.ShouldBeOfType<AuditTarget.Bundled>().Paths.ShouldBe(["lib/B.cs"]);
    }

    [Theory]
    [InlineData("FOUNDRY_AUDIT_READY\n")]
    [InlineData("FOUNDRY_TARGET_PATH lib/B.cs\nFOUNDRY_AUDIT_READY\n")]
    [InlineData("FOUNDRY_TARGET_PATH \nFOUNDRY_TARGET_READY\nFOUNDRY_AUDIT_READY\n")]
    [InlineData("FOUNDRY_TARGET_UNAVAILABLE \nFOUNDRY_AUDIT_READY\n")]
    [InlineData("FOUNDRY_TARGET_UNAVAILABLE\nFOUNDRY_AUDIT_READY\n")]
    [InlineData("FOUNDRY_TARGET_READY\nFOUNDRY_TARGET_PATH lib/B.cs\nFOUNDRY_AUDIT_READY\n")]
    public void WhenATargetWasAskedForButItsBlockIsIncomplete_Fails(string log)
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(0, log, requestedCommit: null, targetRequested: true);

        // Assert
        outcome.ShouldBe(new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(AuditOutputParser.MissingReadyMessage)));
    }

    [Fact]
    public void WhenTheTargetBlockComesBeforeTheSourceBlock_Fails()
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(
            0,
            "FOUNDRY_TARGET_READY\nFOUNDRY_SOURCE_PATH src/A.cs\nFOUNDRY_SOURCE_READY\nFOUNDRY_AUDIT_READY\n",
            Commit,
            targetRequested: true);

        // Assert
        outcome.ShouldBeOfType<AuditPrepareOutcome.Failed>();
    }

    [Theory]
    [InlineData("FOUNDRY_TARGET_READY\nFOUNDRY_AUDIT_READY\n")]
    [InlineData("FOUNDRY_TARGET_UNAVAILABLE no_default_branch\nFOUNDRY_AUDIT_READY\n")]
    public void WhenNoTargetWasAskedForButATargetLineIsPrinted_Fails(string log)
    {
        // Act
        AuditPrepareOutcome outcome = AuditOutputParser.Parse(0, log, requestedCommit: null, targetRequested: false);

        // Assert
        outcome.ShouldBe(new AuditPrepareOutcome.Failed(new FailureReason.ContainerError(AuditOutputParser.MissingReadyMessage)));
    }
}
