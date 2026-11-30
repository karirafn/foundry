using System.Text.Json;

using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.FailureReasonTests;

public sealed class TokenRejected
{
    private const string Detail =
        "fetching the repository failed: fatal: unable to access 'https://oauth2@github.com/o/r.git/': The requested URL returned error: 401";

    [Fact]
    public void CategoryToken_IsTokenRejected()
    {
        // Arrange
        FailureReason reason = new FailureReason.TokenRejected(Detail);

        // Act
        string token = reason.CategoryToken;

        // Assert
        token.ShouldBe("token_rejected");
    }

    [Fact]
    public void Summary_SaysTheProviderRejectedTheTokenAndCarriesTheDetail()
    {
        // Arrange
        FailureReason reason = new FailureReason.TokenRejected(Detail);

        // Act
        string summary = reason.Summary;

        // Assert
        summary.ShouldBe($"The provider rejected the account token: {Detail}");
    }

    [Fact]
    public void WhenSerialized_ContainsTokenRejectedDiscriminator()
    {
        // Arrange
        FailureReason reason = new FailureReason.TokenRejected(Detail);

        // Act
        string json = JsonSerializer.Serialize(reason);

        // Assert
        json.ShouldContain(@"""$type"":""token_rejected""");
    }

    [Fact]
    public void WhenRoundTripped_DeserializesAsTokenRejectedWithItsDetail()
    {
        // Arrange
        FailureReason original = new FailureReason.TokenRejected(Detail);

        // Act
        FailureReason? result = JsonSerializer.Deserialize<FailureReason>(JsonSerializer.Serialize(original));

        // Assert
        result.ShouldBe(original);
    }
}
