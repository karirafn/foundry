using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.Restore.RestoreOutputParserTests;

public sealed class Parse
{
    // The lines workers/publisher/publisher.sh prints in restore mode, as its bats suite
    // (workers/tests/publisher.bats, "restore:" tests) asserts them.
    private const string Head = "4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9";

    [Fact]
    public void APushedResult_CarriesTheNewHeadAndTheFileCount()
    {
        RestoreOutputParser.Parse(0, $"diagnostics\nFOUNDRY_RESTORE result=pushed head={Head} files=2\n")
            .ShouldBe(new RestoreOutcome.Pushed(CommitSha.From(Head), 2));
    }

    [Fact]
    public void AResultLineWithADockerTimestamp_IsReadPastIt()
    {
        RestoreOutputParser.Parse(0, $"2026-12-17T07:40:00.123456789Z FOUNDRY_RESTORE result=pushed head={Head} files=1\r\n")
            .ShouldBe(new RestoreOutcome.Pushed(CommitSha.From(Head), 1));
    }

    [Fact]
    public void AStaleHeadRefusal_CarriesTheStaleHeadReasonWithNoPath()
    {
        RestoreOutputParser.Parse(0, "FOUNDRY_RESTORE_REFUSED reason=stale_head\nFOUNDRY_RESTORE result=refused\n")
            .ShouldBe(new RestoreOutcome.Refused(
                [new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.StaleHead, null)]));
    }

    [Fact]
    public void AFileRefusal_CarriesEachFilesReasonAndWholePathInOrder()
    {
        string log = """
            FOUNDRY_RESTORE_REFUSED reason=blob_unreachable path=fonts/Archivo latin.woff2
            2026-12-17T07:40:00Z FOUNDRY_RESTORE_REFUSED reason=path_changed path=img/logo.png
            FOUNDRY_RESTORE result=refused
            """;

        RestoreOutputParser.Parse(0, log).ShouldBe(new RestoreOutcome.Refused(
        [
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.BlobUnreachable, "fonts/Archivo latin.woff2"),
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.PathChanged, "img/logo.png"),
        ]));
    }

    [Theory]
    [InlineData("permanent")]
    [InlineData("transient")]
    [InlineData("unreachable")]
    [InlineData("refused")]
    [InlineData("rejected")]
    public void AFailedResult_CarriesTheWholeReasonAsItsDetail(string kind)
    {
        RestoreOutputParser.Parse(1, $"FOUNDRY_RESTORE result=failed kind={kind} reason=pushing feat/1-x failed: remote said no\n")
            .ShouldBe(new RestoreOutcome.Failed("pushing feat/1-x failed: remote said no"));
    }

    [Fact]
    public void AFailedReasonHoldingAToken_IsRedacted()
    {
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        RestoreOutcome outcome = RestoreOutputParser.Parse(1, $"FOUNDRY_RESTORE result=failed kind=transient reason=bad {token}\n");

        outcome.ShouldBeOfType<RestoreOutcome.Failed>().Detail.ShouldNotContain(token);
    }

    [Fact]
    public void ALongFailedReason_IsCutTo500Characters()
    {
        RestoreOutcome outcome = RestoreOutputParser.Parse(1, $"FOUNDRY_RESTORE result=failed kind=transient reason={new string('x', 600)}\n");

        outcome.ShouldBeOfType<RestoreOutcome.Failed>().Detail.Length.ShouldBe(500);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("FOUNDRY_REBASE result=up_to_date\n")]
    [InlineData("FOUNDRY_RESTORE result=maybe\n")]
    [InlineData("FOUNDRY_RESTORE result=pushed\n")]
    [InlineData("FOUNDRY_RESTORE result=pushed head=not-a-sha files=1\n")]
    [InlineData("FOUNDRY_RESTORE result=pushed head=" + Head + " files=0\n")]
    [InlineData("FOUNDRY_RESTORE result=refused\n")]
    [InlineData("FOUNDRY_RESTORE_REFUSED reason=odd path=a\nFOUNDRY_RESTORE result=refused\n")]
    [InlineData("FOUNDRY_RESTORE_REFUSED reason=path_changed\nFOUNDRY_RESTORE result=refused\n")]
    [InlineData("FOUNDRY_RESTORE_REFUSED reason=stale_head\nFOUNDRY_RESTORE result=refused head=" + Head + "\n")]
    [InlineData("FOUNDRY_RESTORE result=failed kind=odd reason=x\n")]
    [InlineData("FOUNDRY_RESTORE result=failed\n")]
    [InlineData("echo FOUNDRY_RESTORE result=pushed head=" + Head + " files=1\n")]
    [InlineData("FOUNDRY_RESTORE result=pushed head=" + Head + " files=1\nFOUNDRY_RESTORE result=pushed head=" + Head + " files=1\n")]
    public void OutputWithoutExactlyOneReadableResultLine_IsAFailureWithTheMissingResultMessage(string? log)
    {
        RestoreOutputParser.Parse(0, log)
            .ShouldBe(new RestoreOutcome.Failed(RestoreOutputParser.MissingResultMessage));
    }

    [Fact]
    public void ANonZeroExitWithNoResult_IsAFailureNamingTheExitCodeAndTheLastLine()
    {
        RestoreOutcome outcome = RestoreOutputParser.Parse(137, "fetching\nKilled\n");

        outcome.ShouldBe(new RestoreOutcome.Failed("The Publisher exited with code 137 without a restore result: Killed"));
    }
}
