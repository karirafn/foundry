using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.Rebase.RebaseOutputParserTests;

public sealed class Parse
{
    // The result lines workers/publisher/publisher.sh prints in rebase mode, as its bats suite
    // (workers/tests/publisher.bats, "rebase:" tests) asserts them.
    private const string Head = "4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9";

    [Theory]
    [InlineData("FOUNDRY_REBASE result=up_to_date", typeof(RebaseOutcome.UpToDate))]
    [InlineData("FOUNDRY_REBASE result=clean", typeof(RebaseOutcome.Clean))]
    [InlineData("FOUNDRY_REBASE result=conflict", typeof(RebaseOutcome.Conflict))]
    [InlineData("FOUNDRY_REBASE result=already_upstream", typeof(RebaseOutcome.AlreadyUpstream))]
    [InlineData("FOUNDRY_REBASE result=stale_head", typeof(RebaseOutcome.StaleHead))]
    [InlineData("FOUNDRY_REBASE result=force_push_protected", typeof(RebaseOutcome.ForcePushProtected))]
    [InlineData("FOUNDRY_REBASE result=not_found", typeof(RebaseOutcome.NotFound))]
    public void AResultWithNoFields_ReadsAsItsOutcome(string line, Type expected)
    {
        RebaseOutputParser.Parse(0, $"diagnostics\n{line}\n").GetType().ShouldBe(expected);
    }

    [Fact]
    public void ARebasedResult_CarriesTheNewHead()
    {
        RebaseOutputParser.Parse(0, $"FOUNDRY_REBASE result=rebased head={Head}\n")
            .ShouldBe(new RebaseOutcome.Rebased(CommitSha.From(Head)));
    }

    [Fact]
    public void AResultLineWithADockerTimestamp_IsReadPastIt()
    {
        RebaseOutputParser.Parse(0, "2026-11-30T07:40:00.123456789Z FOUNDRY_REBASE result=conflict\r\n")
            .ShouldBe(new RebaseOutcome.Conflict());
    }

    [Theory]
    [InlineData("permanent", PublishFailureKind.Permanent)]
    [InlineData("transient", PublishFailureKind.Transient)]
    [InlineData("unreachable", PublishFailureKind.Unreachable)]
    [InlineData("refused", PublishFailureKind.Refused)]
    [InlineData("rejected", PublishFailureKind.Rejected)]
    public void AFailedResult_CarriesItsKindAndTheWholeReason(string kind, PublishFailureKind expected)
    {
        RebaseOutputParser.Parse(1, $"FOUNDRY_REBASE result=failed kind={kind} reason=pushing feat/1-x failed: remote said no\n")
            .ShouldBe(new RebaseOutcome.Failed("pushing feat/1-x failed: remote said no", expected));
    }

    [Fact]
    public void AFailedReasonHoldingAToken_IsRedacted()
    {
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        RebaseOutcome outcome = RebaseOutputParser.Parse(1, $"FOUNDRY_REBASE result=failed kind=transient reason=bad {token}\n");

        outcome.ShouldBeOfType<RebaseOutcome.Failed>().Reason.ShouldNotContain(token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("FOUNDRY_PUBLISH result=nothing_to_publish\n")]
    [InlineData("FOUNDRY_REBASE result=maybe\n")]
    [InlineData("FOUNDRY_REBASE result=rebased\n")]
    [InlineData("FOUNDRY_REBASE result=rebased head=not-a-sha\n")]
    [InlineData("FOUNDRY_REBASE result=up_to_date head=" + Head + "\n")]
    [InlineData("FOUNDRY_REBASE result=clean head=" + Head + "\n")]
    [InlineData("FOUNDRY_REBASE result=failed kind=odd reason=x\n")]
    [InlineData("FOUNDRY_REBASE result=failed\n")]
    [InlineData("echo FOUNDRY_REBASE result=up_to_date\n")]
    [InlineData("FOUNDRY_REBASE result=up_to_date\nFOUNDRY_REBASE result=conflict\n")]
    public void OutputWithoutExactlyOneReadableResultLine_IsATransientFailure(string? log)
    {
        RebaseOutputParser.Parse(0, log).ShouldBe(
            new RebaseOutcome.Failed(RebaseOutputParser.MissingResultMessage, PublishFailureKind.Transient));
    }

    [Fact]
    public void ANonZeroExitWithoutAResultLine_NamesTheExitCode()
    {
        RebaseOutputParser.Parse(137, "killed\n").ShouldBe(
            new RebaseOutcome.Failed("The Publisher exited with code 137 without a rebase result: killed", PublishFailureKind.Transient));
    }

    [Fact]
    public void ANonZeroExitWithAnExecFailureLine_IncludesTheLine()
    {
        RebaseOutputParser.Parse(255, "exec /usr/local/bin/publisher.sh: argument list too long\n").ShouldBe(new RebaseOutcome.Failed(
            "The Publisher exited with code 255 without a rebase result: exec /usr/local/bin/publisher.sh: argument list too long",
            PublishFailureKind.Transient));
    }

    [Fact]
    public void ANonZeroExitWhoseLastLineHoldsAToken_DoesNotLeakTheToken()
    {
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        RebaseOutputParser.Parse(1, $"boom {token}\n").ShouldBeOfType<RebaseOutcome.Failed>().Reason.ShouldNotContain(token);
    }
}
