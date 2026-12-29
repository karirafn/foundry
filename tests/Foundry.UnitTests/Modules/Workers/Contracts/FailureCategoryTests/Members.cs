using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.FailureCategoryTests;

public sealed class Members
{
    [Fact]
    public void NonZeroExit_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.NonZeroExit;

        // Assert
        category.Value.ShouldBe(FailureCategory.NonZeroExitToken);
    }

    [Fact]
    public void TimedOut_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.TimedOut;

        // Assert
        category.Value.ShouldBe(FailureCategory.TimedOutToken);
    }

    [Fact]
    public void ContainerError_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.ContainerError;

        // Assert
        category.Value.ShouldBe(FailureCategory.ContainerErrorToken);
    }

    [Fact]
    public void UsageLimited_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.UsageLimited;

        // Assert
        category.Value.ShouldBe(FailureCategory.UsageLimitedToken);
    }

    [Fact]
    public void WorkerBootstrapFailed_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.WorkerBootstrapFailed;

        // Assert
        category.Value.ShouldBe(FailureCategory.WorkerBootstrapFailedToken);
    }

    [Fact]
    public void AuthInvalid_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.AuthInvalid;

        // Assert
        category.Value.ShouldBe(FailureCategory.AuthInvalidToken);
    }

    [Fact]
    public void ProviderError_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.ProviderError;

        // Assert
        category.Value.ShouldBe(FailureCategory.ProviderErrorToken);
    }

    [Fact]
    public void ProviderUnreachable_ValueIsProviderUnreachable()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.ProviderUnreachable;

        // Assert
        category.Value.ShouldBe("provider_unreachable");
    }

    [Fact]
    public void AccessRefused_ValueIsAccessRefused()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.AccessRefused;

        // Assert
        category.Value.ShouldBe("access_refused");
    }

    [Fact]
    public void TokenRejected_ValueIsTokenRejected()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.TokenRejected;

        // Assert
        category.Value.ShouldBe("token_rejected");
    }

    [Fact]
    public void FetchFailed_ValueIsFetchFailed()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.FetchFailed;

        // Assert
        category.Value.ShouldBe("fetch_failed");
    }

    [Fact]
    public void PackageSourceUnreachable_ValueIsPackageSourceUnreachable()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.PackageSourceUnreachable;

        // Assert
        category.Value.ShouldBe("package_source_unreachable");
    }

    [Fact]
    public void PackageRestoreFailed_ValueIsPackageRestoreFailed()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.PackageRestoreFailed;

        // Assert
        category.Value.ShouldBe("package_restore_failed");
    }

    [Fact]
    public void TransientApiError_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.TransientApiError;

        // Assert
        category.Value.ShouldBe(FailureCategory.TransientApiErrorToken);
    }

    [Fact]
    public void StartInterrupted_ValueIsStartInterrupted()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.StartInterrupted;

        // Assert
        category.Value.ShouldBe("start_interrupted");
    }

    [Fact]
    public void AgentKilled_ValueIsAgentKilled()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.AgentKilled;

        // Assert
        category.Value.ShouldBe("agent_killed");
    }

    [Fact]
    public void HostInterrupted_ValueIsHostInterrupted()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.HostInterrupted;

        // Assert
        category.Value.ShouldBe("host_interrupted");
    }

    [Fact]
    public void CreditsExhausted_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.CreditsExhausted;

        // Assert
        category.Value.ShouldBe(FailureCategory.CreditsExhaustedToken);
    }

    [Fact]
    public void Cancelled_ValueIsCancelled()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.Cancelled;

        // Assert
        category.Value.ShouldBe("cancelled");
    }

    [Fact]
    public void TurnLimit_ValueIsTurnLimit()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.TurnLimit;

        // Assert
        category.Value.ShouldBe("turn_limit");
    }

    [Fact]
    public void PrClosed_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.PrClosed;

        // Assert
        category.Value.ShouldBe(FailureCategory.PrClosedToken);
    }

    [Fact]
    public void BlockerCycle_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.BlockerCycle;

        // Assert
        category.Value.ShouldBe(FailureCategory.BlockerCycleToken);
    }

    [Fact]
    public void BlockerLinkFailed_ValueMatchesToken()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.BlockerLinkFailed;

        // Assert
        category.Value.ShouldBe(FailureCategory.BlockerLinkFailedToken);
    }

    [Fact]
    public void IssueClosed_ValueIsIssueClosed()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.IssueClosed;

        // Assert
        category.Value.ShouldBe("issue_closed");
    }

    [Fact]
    public void RepositoryRemoved_ValueIsRepositoryRemoved()
    {
        // Arrange

        // Act
        FailureCategory category = FailureCategory.RepositoryRemoved;

        // Assert
        category.Value.ShouldBe("repository_removed");
    }

    [Fact]
    public void WhenTwoInstancesHaveSameToken_AreEqual()
    {
        // Arrange
        FailureCategory a = FailureCategory.PrClosed;
        FailureCategory b = FailureCategory.FromToken(FailureCategory.PrClosedToken);

        // Act

        // Assert
        a.ShouldBe(b);
    }

    [Fact]
    public void WhenTwoInstancesHaveDifferentTokens_AreNotEqual()
    {
        // Arrange
        FailureCategory a = FailureCategory.PrClosed;
        FailureCategory b = FailureCategory.NonZeroExit;

        // Act

        // Assert
        a.ShouldNotBe(b);
    }

    [Fact]
    public void ToString_ReturnsTokenValue()
    {
        // Arrange
        FailureCategory category = FailureCategory.TransientApiError;

        // Act
        string result = category.ToString();

        // Assert
        result.ShouldBe(FailureCategory.TransientApiErrorToken);
    }

    [Fact]
    public void WhenFromTokenCalledWithUnknownToken_ThrowsInvalidOperationException()
    {
        // Arrange
        const string unknownToken = "bogus_token";

        // Act
        Action act = () => FailureCategory.FromToken(unknownToken);

        // Assert
        Should.Throw<InvalidOperationException>(act);
    }
}
