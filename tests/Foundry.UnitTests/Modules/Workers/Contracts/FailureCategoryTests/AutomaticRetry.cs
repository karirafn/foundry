using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.FailureCategoryTests;

public sealed class AutomaticRetry
{
    [Fact]
    public void TransientApiError_AllowsTwoRetries()
    {
        // Act
        AutomaticRetrySchedule? schedule = FailureCategory.TransientApiError.AutomaticRetry;

        // Assert
        schedule.ShouldNotBeNull().MaxRetries.ShouldBe(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TransientApiError_BacksOffOneMinuteBeforeEachRetry(int consecutiveFailures)
    {
        // Act
        TimeSpan backoff = FailureCategory.TransientApiError.AutomaticRetry!.BackoffAfter(consecutiveFailures);

        // Assert
        backoff.ShouldBe(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void StartInterrupted_AllowsTwoRetries()
    {
        // Act
        AutomaticRetrySchedule? schedule = FailureCategory.StartInterrupted.AutomaticRetry;

        // Assert
        schedule.ShouldNotBeNull().MaxRetries.ShouldBe(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void StartInterrupted_BacksOffOneMinuteBeforeEachRetry(int consecutiveFailures)
    {
        // Act
        TimeSpan backoff = FailureCategory.StartInterrupted.AutomaticRetry!.BackoffAfter(consecutiveFailures);

        // Assert
        backoff.ShouldBe(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void AgentKilled_AllowsTwoRetries()
    {
        // Act
        AutomaticRetrySchedule? schedule = FailureCategory.AgentKilled.AutomaticRetry;

        // Assert
        schedule.ShouldNotBeNull().MaxRetries.ShouldBe(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AgentKilled_BacksOffOneMinuteBeforeEachRetry(int consecutiveFailures)
    {
        // Act
        TimeSpan backoff = FailureCategory.AgentKilled.AutomaticRetry!.BackoffAfter(consecutiveFailures);

        // Assert
        backoff.ShouldBe(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void HostInterrupted_AllowsTwoRetries()
    {
        // Act
        AutomaticRetrySchedule? schedule = FailureCategory.HostInterrupted.AutomaticRetry;

        // Assert
        schedule.ShouldNotBeNull().MaxRetries.ShouldBe(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void HostInterrupted_BacksOffOneMinuteBeforeEachRetry(int consecutiveFailures)
    {
        // Act
        TimeSpan backoff = FailureCategory.HostInterrupted.AutomaticRetry!.BackoffAfter(consecutiveFailures);

        // Assert
        backoff.ShouldBe(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void ProviderUnreachable_AllowsFiveRetries()
    {
        // Act
        AutomaticRetrySchedule? schedule = FailureCategory.ProviderUnreachable.AutomaticRetry;

        // Assert
        schedule.ShouldNotBeNull().MaxRetries.ShouldBe(5);
    }

    [Fact]
    public void ProviderUnreachable_BacksOffDoublingFromTwoMinutes()
    {
        // Act
        TimeSpan[] backoffs = [.. FailureCategory.ProviderUnreachable.AutomaticRetry!.Backoffs];

        // Assert
        backoffs.ShouldBe(
        [
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(4),
            TimeSpan.FromMinutes(8),
            TimeSpan.FromMinutes(16),
            TimeSpan.FromMinutes(32),
        ]);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    public void ProviderUnreachable_BackoffAfterAStreakIsTheNextRetrysBackoff(int consecutiveFailures, int minutes)
    {
        // Act
        TimeSpan backoff = FailureCategory.ProviderUnreachable.AutomaticRetry!.BackoffAfter(consecutiveFailures);

        // Assert
        backoff.ShouldBe(TimeSpan.FromMinutes(minutes));
    }

    [Fact]
    public void AccessRefused_BacksOffDoublingFromTwoMinutesForFiveRetries()
    {
        // Act
        TimeSpan[] backoffs = [.. FailureCategory.AccessRefused.AutomaticRetry!.Backoffs];

        // Assert
        backoffs.ShouldBe(
        [
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(4),
            TimeSpan.FromMinutes(8),
            TimeSpan.FromMinutes(16),
            TimeSpan.FromMinutes(32),
        ]);
    }

    [Fact]
    public void TokenRejected_BacksOffDoublingFromTwoMinutesForFiveRetries()
    {
        // Act
        TimeSpan[] backoffs = [.. FailureCategory.TokenRejected.AutomaticRetry!.Backoffs];

        // Assert
        backoffs.ShouldBe(
        [
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(4),
            TimeSpan.FromMinutes(8),
            TimeSpan.FromMinutes(16),
            TimeSpan.FromMinutes(32),
        ]);
    }

    [Fact]
    public void FetchFailed_BacksOffDoublingFromTwoMinutesForFiveRetries()
    {
        // Act
        TimeSpan[] backoffs = [.. FailureCategory.FetchFailed.AutomaticRetry!.Backoffs];

        // Assert
        backoffs.ShouldBe(
        [
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(4),
            TimeSpan.FromMinutes(8),
            TimeSpan.FromMinutes(16),
            TimeSpan.FromMinutes(32),
        ]);
    }

    [Fact]
    public void PackageSourceUnreachable_BacksOffDoublingFromTwoMinutesForFiveRetries()
    {
        // Act
        TimeSpan[] backoffs = [.. FailureCategory.PackageSourceUnreachable.AutomaticRetry!.Backoffs];

        // Assert
        backoffs.ShouldBe(
        [
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(4),
            TimeSpan.FromMinutes(8),
            TimeSpan.FromMinutes(16),
            TimeSpan.FromMinutes(32),
        ]);
    }

    [Fact]
    public void PackageRestoreFailed_BacksOffDoublingFromTwoMinutesForFiveRetries()
    {
        // Act
        TimeSpan[] backoffs = [.. FailureCategory.PackageRestoreFailed.AutomaticRetry!.Backoffs];

        // Assert
        backoffs.ShouldBe(
        [
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(4),
            TimeSpan.FromMinutes(8),
            TimeSpan.FromMinutes(16),
            TimeSpan.FromMinutes(32),
        ]);
    }

    public static TheoryData<string> NonRetryableTokens =>
    [
        FailureCategory.NonZeroExitToken,
        FailureCategory.TimedOutToken,
        FailureCategory.ContainerErrorToken,
        FailureCategory.UsageLimitedToken,
        FailureCategory.WorkerBootstrapFailedToken,
        FailureCategory.AuthInvalidToken,
        FailureCategory.ProviderErrorToken,
        FailureCategory.CreditsExhaustedToken,
        FailureCategory.ModelUnavailableToken,
        FailureCategory.PrClosedToken,
        FailureCategory.CancelledToken,
        FailureCategory.TurnLimitToken,
        FailureCategory.VerdictInvalidToken,
        FailureCategory.PublishFailedToken,
        FailureCategory.PublishExpiredToken,
        FailureCategory.RunDiscardedToken,
        FailureCategory.BlockerCycleToken,
        FailureCategory.BlockerLinkFailedToken,
        FailureCategory.IssueClosedToken,
        FailureCategory.RepositoryRemovedToken,
    ];

    [Theory]
    [MemberData(nameof(NonRetryableTokens))]
    public void EveryOtherCategory_HasNoSchedule(string token)
    {
        // Act
        FailureCategory category = FailureCategory.FromToken(token);

        // Assert
        category.AutomaticRetry.ShouldBeNull();
    }

    [Fact]
    public void AutoRetryable_IsEveryCategoryWithASchedule()
    {
        // Act
        IReadOnlyCollection<FailureCategory> autoRetryable = FailureCategory.AutoRetryable;

        // Assert
        autoRetryable.ShouldBe(
            [
                FailureCategory.ProviderUnreachable,
                FailureCategory.FetchFailed,
                FailureCategory.AccessRefused,
                FailureCategory.TokenRejected,
                FailureCategory.PackageSourceUnreachable,
                FailureCategory.PackageRestoreFailed,
                FailureCategory.TransientApiError,
                FailureCategory.StartInterrupted,
                FailureCategory.AgentKilled,
                FailureCategory.HostInterrupted,
            ],
            ignoreOrder: true);
    }

    [Theory]
    [InlineData(FailureCategory.TransientApiErrorToken, true)]
    [InlineData(FailureCategory.ProviderUnreachableToken, true)]
    [InlineData(FailureCategory.FetchFailedToken, true)]
    [InlineData(FailureCategory.AccessRefusedToken, true)]
    [InlineData(FailureCategory.TokenRejectedToken, true)]
    [InlineData(FailureCategory.PackageSourceUnreachableToken, true)]
    [InlineData(FailureCategory.PackageRestoreFailedToken, true)]
    [InlineData(FailureCategory.StartInterruptedToken, true)]
    [InlineData(FailureCategory.AgentKilledToken, true)]
    [InlineData(FailureCategory.HostInterruptedToken, true)]
    [InlineData(FailureCategory.NonZeroExitToken, false)]
    [InlineData("not_a_category", false)]
    public void IsAutoRetryableToken_IsTrueOnlyForATokenWhoseCategoryHasASchedule(string token, bool expected)
    {
        // Act
        bool result = FailureCategory.IsAutoRetryableToken(token);

        // Assert
        result.ShouldBe(expected);
    }

    [Fact]
    public void ShortestFirstAutomaticRetryBackoff_IsTheSmallestFirstBackoffOfAnyAutoRetryableCategory()
    {
        // Act
        TimeSpan shortest = FailureCategory.ShortestFirstAutomaticRetryBackoff;

        // Assert
        shortest.ShouldBe(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void IsAutoRetryableToken_IsFalseForNull()
    {
        // Act
        bool result = FailureCategory.IsAutoRetryableToken(null);

        // Assert
        result.ShouldBeFalse();
    }
}
