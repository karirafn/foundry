using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.Publish.PublishOutputParserTests;

public sealed class Parse
{
    private const string Sha = "3333333333333333333333333333333333333333";

    [Fact]
    public void APublishedLine_YieldsTheHeadCountAndCommitSubjects()
    {
        // Arrange
        string log = $"""
            fetching...
            FOUNDRY_RUN_COMMIT {Sha} feat: add retry
            2026-11-11T12:00:00.123Z FOUNDRY_RUN_COMMIT {Sha} fix: handle timeout
            FOUNDRY_PUBLISH result=published head={Sha} commits=4
            """;

        // Act
        PublishResult result = PublishOutputParser.Parse(0, log);

        // Assert
        result.ShouldBeOfType<PublishResult.Published>().ShouldSatisfyAllConditions(
            published => published.Head.ShouldBe(CommitSha.From(Sha)),
            published => published.BranchCommitCount.ShouldBe(4),
            published => published.CommitSubjects.ShouldBe(["feat: add retry", "fix: handle timeout"]));
    }

    [Fact]
    public void NothingToPublish_IsRead()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(0, "FOUNDRY_PUBLISH result=nothing_to_publish\n");

        // Assert
        result.ShouldBeOfType<PublishResult.NothingToPublish>();
    }

    [Fact]
    public void ADivergedLine_YieldsBothBranches()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            0,
            $"FOUNDRY_PUBLISH result=diverged branch=feat/42-x side_branch=feat/42-x-run-abc head={Sha}\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Diverged>().ShouldSatisfyAllConditions(
            diverged => diverged.Branch.ShouldBe(BranchName.From("feat/42-x")),
            diverged => diverged.SideBranch.ShouldBe(BranchName.From("feat/42-x-run-abc")));
    }

    [Fact]
    public void ADivergedLineWithoutAReason_IsABranchThatMoved()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            0,
            $"FOUNDRY_PUBLISH result=diverged branch=feat/42-x side_branch=feat/42-x-run-abc head={Sha}\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Diverged>().Reason.ShouldBe(BranchDivergenceReason.BranchMoved);
    }

    // ADR 0101: the provider refused the lease push of a rebased tip because the branch is protected from force pushes.
    [Fact]
    public void ADivergedLineWithTheForcePushProtectedReason_KeepsTheReason()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            0,
            $"FOUNDRY_PUBLISH result=diverged branch=feat/42-x side_branch=feat/42-x-run-abc head={Sha} reason=force-push-protected\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Diverged>().ShouldSatisfyAllConditions(
            diverged => diverged.SideBranch.ShouldBe(BranchName.From("feat/42-x-run-abc")),
            diverged => diverged.Reason.ShouldBe(BranchDivergenceReason.ForcePushProtected));
    }

    [Fact]
    public void ADivergedLineWithAnUnknownReason_IsNotAResult()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            0,
            $"FOUNDRY_PUBLISH result=diverged branch=feat/42-x side_branch=feat/42-x-run-abc head={Sha} reason=something-else\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().Reason.ShouldBe(PublishOutputParser.MissingResultMessage);
    }

    [Theory]
    [InlineData("transient", PublishFailureKind.Transient)]
    [InlineData("permanent", PublishFailureKind.Permanent)]
    [InlineData("unreachable", PublishFailureKind.Unreachable)]
    [InlineData("refused", PublishFailureKind.Refused)]
    [InlineData("rejected", PublishFailureKind.Rejected)]
    public void AFailedLine_KeepsItsKindAndTheWholeReason(string kind, PublishFailureKind expected)
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            1,
            $"FOUNDRY_PUBLISH result=failed kind={kind} reason=could not reach the repository: timed out\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().ShouldSatisfyAllConditions(
            failed => failed.Kind.ShouldBe(expected),
            failed => failed.Reason.ShouldBe("could not reach the repository: timed out"));
    }

    // An unreachable provider is retried like any transient failure, and is also what pauses its host (#885).
    [Fact]
    public void AnUnreachableFailure_IsTransientAndMarkedUnreachable()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            1,
            "FOUNDRY_PUBLISH result=failed kind=unreachable reason=could not reach the repository: Could not resolve host\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().ShouldSatisfyAllConditions(
            failed => failed.Transient.ShouldBeTrue(),
            failed => failed.Unreachable.ShouldBeTrue());
    }

    [Theory]
    [InlineData("transient")]
    [InlineData("rejected")]
    [InlineData("refused")]
    [InlineData("permanent")]
    public void AnyOtherFailure_IsNotMarkedUnreachable(string kind)
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(1, $"FOUNDRY_PUBLISH result=failed kind={kind} reason=x\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().Unreachable.ShouldBeFalse();
    }

    // A refused token is retried with backoff, but it is not transient: the repository is probed again first.
    [Fact]
    public void ARefusedFailure_IsNotTransientAndIsMarkedRefused()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            1,
            "FOUNDRY_PUBLISH result=failed kind=refused reason=could not reach the repository: fatal: repository 'x' not found\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().ShouldSatisfyAllConditions(
            failed => failed.Transient.ShouldBeFalse(),
            failed => failed.Refused.ShouldBeTrue());
    }

    [Theory]
    [InlineData("transient")]
    [InlineData("permanent")]
    [InlineData("rejected")]
    [InlineData("unreachable")]
    public void AnyOtherFailure_IsNotMarkedRefused(string kind)
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(1, $"FOUNDRY_PUBLISH result=failed kind={kind} reason=x\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().Refused.ShouldBeFalse();
    }

    // A rejected token is retried with backoff, as a transient failure is, but it is not transient: the account token is
    // confirmed before the next attempt.
    [Fact]
    public void ARejectedFailure_IsNotTransientAndIsMarkedRejected()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            1,
            "FOUNDRY_PUBLISH result=failed kind=rejected reason=could not reach the repository: fatal: Authentication failed for 'x'\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().ShouldSatisfyAllConditions(
            failed => failed.Transient.ShouldBeFalse(),
            failed => failed.Refused.ShouldBeFalse(),
            failed => failed.Rejected.ShouldBeTrue());
    }

    [Theory]
    [InlineData("transient")]
    [InlineData("permanent")]
    [InlineData("unreachable")]
    [InlineData("refused")]
    public void AnyOtherFailure_IsNotMarkedRejected(string kind)
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(1, $"FOUNDRY_PUBLISH result=failed kind={kind} reason=x\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().Rejected.ShouldBeFalse();
    }

    [Fact]
    public void ATokenInTheReason_IsRedacted()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(
            1,
            "FOUNDRY_PUBLISH result=failed kind=permanent reason=auth failed for ghp_abcdefghijklmnopqrstuvwxyz0123456789\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().Reason.ShouldNotContain("ghp_abcdefghijklmnopqrstuvwxyz0123456789");
    }

    [Fact]
    public void NoResultLine_AfterACrash_IsATransientFailure()
    {
        // Act
        PublishResult result = PublishOutputParser.Parse(137, "killed\n");

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().Transient.ShouldBeTrue();
    }

    [Fact]
    public void TwoResultLines_AreNotTrusted()
    {
        // Arrange
        string log = $"""
            FOUNDRY_PUBLISH result=nothing_to_publish
            FOUNDRY_PUBLISH result=published head={Sha} commits=1
            """;

        // Act
        PublishResult result = PublishOutputParser.Parse(0, log);

        // Assert
        result.ShouldBeOfType<PublishResult.Failed>().Reason.ShouldBe(PublishOutputParser.MissingResultMessage);
    }

    [Fact]
    public void ANonZeroExitWithAnExecFailureLine_IncludesTheLine()
    {
        PublishOutputParser.Parse(255, "exec /usr/local/bin/publisher.sh: argument list too long\n").ShouldBe(new PublishResult.Failed(
            "The Publisher exited with code 255 without a publish result: exec /usr/local/bin/publisher.sh: argument list too long",
            PublishFailureKind.Transient));
    }

    [Fact]
    public void ANonZeroExitWhoseLastLineHoldsAToken_DoesNotLeakTheToken()
    {
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        PublishOutputParser.Parse(1, $"boom {token}\n").ShouldBeOfType<PublishResult.Failed>().Reason.ShouldNotContain(token);
    }
}
