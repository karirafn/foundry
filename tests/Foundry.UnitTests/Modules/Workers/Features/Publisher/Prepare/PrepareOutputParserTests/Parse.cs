using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publisher.Prepare.PrepareOutputParserTests;

public sealed class Parse
{
    private const string DefaultSha = "1111111111111111111111111111111111111111";
    private const string BranchSha = "2222222222222222222222222222222222222222";

    private static readonly PrepareOutcome MissingBase =
        new PrepareOutcome.Failed(new FailureReason.ContainerError(PrepareOutputParser.MissingBaseMessage));

    [Fact]
    public void WhenTheBaseLineReportsTheDefaultBranch_ReturnsItsHead()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            0,
            $"some git noise\nFOUNDRY_BASE default_branch=main default_sha={DefaultSha}\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Prepared(new RunBase(CommitSha.From(DefaultSha), RunBranchHead: null)));
    }

    [Fact]
    public void WhenTheLineCarriesADockerTimestamp_ReadsPastIt()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            0,
            $"2026-11-11T10:00:00.123456789Z FOUNDRY_BASE default_branch=main default_sha={DefaultSha} branch_sha={BranchSha}\r\n",
            expectsRunBranch: true);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Prepared(new RunBase(CommitSha.From(DefaultSha), CommitSha.From(BranchSha))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("FOUNDRY_BASE default_branch=main\n")]
    [InlineData("FOUNDRY_BASE default_sha=not-a-sha\n")]
    [InlineData("FOUNDRY_BASE default_sha=1111111111111111111111111111111111111111 default_sha=1111111111111111111111111111111111111111\n")]
    [InlineData("echo FOUNDRY_BASE default_sha=1111111111111111111111111111111111111111\n")]
    [InlineData("FOUNDRY_BASE default_sha=1111111111111111111111111111111111111111\nFOUNDRY_BASE default_sha=1111111111111111111111111111111111111111\n")]
    public void WhenExitZeroWithoutOneValidBaseLine_FailsAsAContainerError(string log)
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(0, log, expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(MissingBase);
    }

    [Fact]
    public void WhenARunBranchWasExpectedButNotReported_FailsAsAContainerError()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(0, $"FOUNDRY_BASE default_sha={DefaultSha}\n", expectsRunBranch: true);

        // Assert
        outcome.ShouldBe(MissingBase);
    }

    [Fact]
    public void WhenARunBranchWasReportedButNotExpected_FailsAsAContainerError()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            0,
            $"FOUNDRY_BASE default_sha={DefaultSha} branch_sha={BranchSha}\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(MissingBase);
    }

    [Fact]
    public void WhenNonZeroWithTheSentinel_FailsTheBootstrapWithItsDetail()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "2026-11-11T10:00:00Z FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the repository has no default branch to clone (is it empty?)\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.WorkerBootstrapFailed(
            "FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the repository has no default branch to clone (is it empty?)")));
    }

    [Fact]
    public void WhenNonZeroWithTheUnreachableSentinel_FailsAsProviderUnreachableWithGitsError()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "Provider unreachable on attempt 1 of 4; retrying in 5s\n"
            + "2026-11-13T10:00:00Z FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: "
            + "fatal: unable to access 'https://gitlab.com/o/r.git/': Could not resolve host: gitlab.com\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.ProviderUnreachable(
            "fatal: unable to access 'https://gitlab.com/o/r.git/': Could not resolve host: gitlab.com")));
    }

    [Fact]
    public void WhenTheUnreachableSentinelCarriesASecret_ItIsRedacted()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: "
            + "fatal: unable to access 'https://ghp_abcdefghijklmnopqrstuvwxyz0123456789@github.com/o/r.git'\n",
            expectsRunBranch: false);

        // Assert
        FailureReason reason = outcome.ShouldBeOfType<PrepareOutcome.Failed>().Reason;
        reason.ShouldBeOfType<FailureReason.ProviderUnreachable>().Detail
            .ShouldNotContain("ghp_abcdefghijklmnopqrstuvwxyz0123456789");
    }

    [Fact]
    public void WhenNonZeroWithTheFetchSentinel_FailsAsFetchFailedWithGitsError()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "Prepare's provider step failed, transient (attempt 1 of 4); retrying in 5s\n"
            + "2026-11-20T10:00:00Z FOUNDRY_BOOTSTRAP_FAILED stage=fetch detail=fetching the repository failed: "
            + "fatal: fetch-pack: invalid index-pack output\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.FetchFailed(
            "fatal: fetch-pack: invalid index-pack output")));
    }

    [Fact]
    public void WhenTheFetchSentinelNamesTheLsRemoteStep_FailsAsFetchFailedKeepingTheStep()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "FOUNDRY_BOOTSTRAP_FAILED stage=fetch detail=could not reach the repository: remote: API rate limit exceeded\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.FetchFailed(
            "could not reach the repository: remote: API rate limit exceeded")));
    }

    [Fact]
    public void WhenTheFetchSentinelCarriesASecret_ItIsRedacted()
    {
        // Arrange
        string token = "ghp" + "_abcdefghijklmnopqrstuvwxyz0123456789";

        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "FOUNDRY_BOOTSTRAP_FAILED stage=fetch detail=fetching the repository failed: "
            + $"fatal: unable to access 'https://{token}@github.com/o/r.git': early EOF\n",
            expectsRunBranch: false);

        // Assert
        FailureReason reason = outcome.ShouldBeOfType<PrepareOutcome.Failed>().Reason;
        reason.ShouldBeOfType<FailureReason.FetchFailed>().Detail
            .ShouldNotContain(token);
    }

    [Fact]
    public void WhenNonZeroWithTheRefusedSentinel_FailsAsAccessRefusedWithTheStepAndGitsError()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "2026-11-27T10:00:00Z FOUNDRY_BOOTSTRAP_FAILED stage=refused detail=could not reach the repository: "
            + "fatal: repository 'https://gitlab.com/o/r.git/' not found\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.AccessRefused(
            "could not reach the repository: fatal: repository 'https://gitlab.com/o/r.git/' not found")));
    }

    [Fact]
    public void WhenTheRefusedSentinelCarriesASecret_ItIsRedacted()
    {
        // Arrange
        string token = "ghp" + "_abcdefghijklmnopqrstuvwxyz0123456789";

        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            $"FOUNDRY_BOOTSTRAP_FAILED stage=refused detail=fetching the repository failed: remote: {token} denied\n",
            expectsRunBranch: false);

        // Assert
        FailureReason reason = outcome.ShouldBeOfType<PrepareOutcome.Failed>().Reason;
        reason.ShouldBeOfType<FailureReason.AccessRefused>().Detail.ShouldNotContain(token);
    }

    [Fact]
    public void WhenNonZeroWithTheRejectedSentinel_FailsAsTokenRejectedWithTheStepAndGitsError()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "2026-11-30T10:00:00Z FOUNDRY_BOOTSTRAP_FAILED stage=rejected detail=could not reach the repository: "
            + "fatal: Authentication failed for 'https://gitlab.com/o/r.git/'\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.TokenRejected(
            "could not reach the repository: fatal: Authentication failed for 'https://gitlab.com/o/r.git/'")));
    }

    [Fact]
    public void WhenTheRejectedSentinelCarriesASecret_ItIsRedacted()
    {
        // Arrange
        string token = "ghp" + "_abcdefghijklmnopqrstuvwxyz0123456789";

        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            $"FOUNDRY_BOOTSTRAP_FAILED stage=rejected detail=fetching the repository failed: remote: {token} rejected\n",
            expectsRunBranch: false);

        // Assert
        FailureReason reason = outcome.ShouldBeOfType<PrepareOutcome.Failed>().Reason;
        reason.ShouldBeOfType<FailureReason.TokenRejected>().Detail.ShouldNotContain(token);
    }

    [Fact]
    public void WhenTheCloneSentinelNamesAFetchFailure_StillFailsTheBootstrap()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=fetching the repository failed: fatal: Authentication failed\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.WorkerBootstrapFailed(
            "FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=fetching the repository failed: fatal: Authentication failed")));
    }

    [Fact]
    public void WhenTheCloneSentinelNamesAnUnreachableHost_StillFailsTheBootstrap()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=could not reach the repository: fatal: Authentication failed\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.WorkerBootstrapFailed(
            "FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=could not reach the repository: fatal: Authentication failed")));
    }

    [Fact]
    public void WhenTheSentinelCarriesASecret_ItIsRedacted()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(
            1,
            "FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=fatal: unable to access 'https://ghp_abcdefghijklmnopqrstuvwxyz0123456789@github.com/o/r.git'\n",
            expectsRunBranch: false);

        // Assert
        outcome.ShouldBeOfType<PrepareOutcome.Failed>().Reason.Summary.ShouldNotContain("ghp_abcdefghijklmnopqrstuvwxyz0123456789");
    }

    [Fact]
    public void WhenNonZeroWithoutTheSentinel_FailsAsAContainerErrorNamingTheExitCode()
    {
        // Act
        PrepareOutcome outcome = PrepareOutputParser.Parse(137, null, expectsRunBranch: false);

        // Assert
        outcome.ShouldBe(new PrepareOutcome.Failed(new FailureReason.ContainerError(
            "The Publisher exited with code 137 before preparing the run's base.")));
    }

    [Fact]
    public void WhenNonZeroWithAnExecFailureLine_IncludesTheLine()
    {
        PrepareOutputParser.Parse(255, "exec /usr/local/bin/publisher.sh: argument list too long\n", expectsRunBranch: false)
            .ShouldBe(new PrepareOutcome.Failed(new FailureReason.ContainerError(
                "The Publisher exited with code 255 before preparing the run's base: exec /usr/local/bin/publisher.sh: argument list too long")));
    }

    [Fact]
    public void WhenNonZeroAndTheLastLineHoldsAToken_DoesNotLeakTheToken()
    {
        string token = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

        PrepareOutputParser.Parse(1, $"boom {token}\n", expectsRunBranch: false)
            .ShouldBeOfType<PrepareOutcome.Failed>().Reason.Summary.ShouldNotContain(token);
    }
}
