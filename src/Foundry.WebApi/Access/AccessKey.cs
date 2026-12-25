using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Foundry.WebApi.Access;

/// <summary>
/// The secret the operator enters once per browser to obtain an Operator Session. Generated keys hold 256 random bits;
/// a key the operator wrote into the file themselves must still be at least <see cref="MinimumLength"/> characters.
/// </summary>
internal sealed class AccessKey
{
    public const int MinimumLength = 32;

    private const int GeneratedByteCount = 32;

    private readonly byte[] _hash;

    private AccessKey(string value)
    {
        Value = value;
        _hash = Hash(value);
        Fingerprint = Base64Url.EncodeToString(_hash);
    }

    public string Value { get; }

    /// <summary>The base64url SHA-256 of the key, carried in the session cookie to bind it to this key.</summary>
    public string Fingerprint { get; }

    public static AccessKey Generate() =>
        new(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(GeneratedByteCount)));

    public static bool TryParse(string text, [NotNullWhen(true)] out AccessKey? key)
    {
        ArgumentNullException.ThrowIfNull(text);

        string trimmed = text.Trim();
        key = trimmed.Length >= MinimumLength ? new AccessKey(trimmed) : null;
        return key is not null;
    }

    /// <summary>
    /// Compares hashes rather than the strings, so the time taken reveals neither the matching prefix nor the key's length.
    /// </summary>
    public bool Matches(string? candidate) =>
        candidate is not null && CryptographicOperations.FixedTimeEquals(Hash(candidate), _hash);

    public bool HasFingerprint(string? fingerprint) =>
        fingerprint is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(fingerprint), Encoding.UTF8.GetBytes(Fingerprint));

    /// <summary>Keeps the key out of any log line or exception message that formats this object.</summary>
    public override string ToString() => nameof(AccessKey);

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
