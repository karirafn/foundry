using Foundry.WebApi.Access;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Access.AccessKeyTests;

public sealed class AccessKeyBehaviour
{
    private const string ValidText = "0123456789abcdefghijklmnopqrstuv";

    [Fact]
    public void Generate_Holds32RandomBytesAsBase64Url()
    {
        // Act
        AccessKey key = AccessKey.Generate();

        // Assert
        key.Value.Length.ShouldBe(43);
        key.Value.ShouldMatch("^[A-Za-z0-9_-]+$");
        System.Buffers.Text.Base64Url.DecodeFromChars(key.Value).Length.ShouldBe(32);
    }

    [Fact]
    public void Generate_ReturnsADifferentKeyEachTime()
    {
        // Act
        AccessKey first = AccessKey.Generate();
        AccessKey second = AccessKey.Generate();

        // Assert
        first.Value.ShouldNotBe(second.Value);
    }

    [Fact]
    public void TryParse_TrimsSurroundingWhitespace()
    {
        // Act
        bool parsed = AccessKey.TryParse($"  {ValidText}\n", out AccessKey? key);

        // Assert
        parsed.ShouldBeTrue();
        key!.Value.ShouldBe(ValidText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("0123456789abcdefghijklmnopqrstu")]
    [InlineData("  0123456789abcdefghijklmnopqrstu  ")]
    public void TryParse_RefusesTextShorterThan32CharactersAfterTrimming(string text)
    {
        // Act
        bool parsed = AccessKey.TryParse(text, out AccessKey? key);

        // Assert
        parsed.ShouldBeFalse();
        key.ShouldBeNull();
    }

    [Fact]
    public void Matches_TheSameValue()
    {
        // Arrange
        AccessKey key = Parse(ValidText);

        // Act
        bool matches = key.Matches(ValidText);

        // Assert
        matches.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789abcdefghijklmnopqrstuw")]
    [InlineData("0123456789abcdefghijklmnopqrstuvx")]
    [InlineData(" 0123456789abcdefghijklmnopqrstuv")]
    public void DoesNotMatch_AnyOtherValue(string? candidate)
    {
        // Arrange
        AccessKey key = Parse(ValidText);

        // Act
        bool matches = key.Matches(candidate);

        // Assert
        matches.ShouldBeFalse();
    }

    [Fact]
    public void Fingerprint_IsTheBase64UrlSha256OfTheKey()
    {
        // Arrange
        AccessKey key = Parse(ValidText);
        string expected = System.Buffers.Text.Base64Url.EncodeToString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ValidText)));

        // Act
        string fingerprint = key.Fingerprint;

        // Assert
        fingerprint.ShouldBe(expected);
    }

    [Fact]
    public void HasFingerprint_IsFalseForAnotherKeysFingerprint()
    {
        // Arrange
        AccessKey key = Parse(ValidText);
        AccessKey other = AccessKey.Generate();

        // Act / Assert
        key.HasFingerprint(key.Fingerprint).ShouldBeTrue();
        key.HasFingerprint(other.Fingerprint).ShouldBeFalse();
        key.HasFingerprint(null).ShouldBeFalse();
    }

    [Fact]
    public void ToString_DoesNotRevealTheKey()
    {
        // Arrange
        AccessKey key = Parse(ValidText);

        // Act
        string text = key.ToString();

        // Assert
        text.ShouldNotContain(ValidText);
    }

    private static AccessKey Parse(string text)
    {
        AccessKey.TryParse(text, out AccessKey? key).ShouldBeTrue();
        return key!;
    }
}
