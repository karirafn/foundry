using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// Writes a <see cref="BranchRebaseOutcome"/> as <c>{"kind":"&lt;token&gt;"}</c>, with <c>head_sha</c> for
/// <c>rebased</c> and <c>reason</c> for <c>transient</c>, so a queued outbox payload stays readable whatever the
/// variant's CLR name.
/// </summary>
public sealed class BranchRebaseOutcomeJsonConverter : JsonConverter<BranchRebaseOutcome>
{
    public const string UpToDateToken = "up_to_date";
    public const string CleanToken = "clean";
    public const string RebasedToken = "rebased";
    public const string ConflictToken = "conflict";
    public const string StaleHeadToken = "stale_head";
    public const string ForcePushProtectedToken = "force_push_protected";
    public const string AlreadyUpstreamToken = "already_upstream";
    public const string NotFoundToken = "not_found";
    public const string PermissionDeniedToken = "permission_denied";
    public const string TransientToken = "transient";

    private const string KindProperty = "kind";
    private const string HeadShaProperty = "head_sha";
    private const string ReasonProperty = "reason";

    public override BranchRebaseOutcome Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException(
                $"Expected a JSON object for {nameof(BranchRebaseOutcome)} but got {reader.TokenType}.");
        }

        string? kind = null;
        string? headSha = null;
        string? reason = null;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string? property = reader.GetString();
            reader.Read();

            switch (property)
            {
                case KindProperty:
                    kind = ReadString(ref reader, KindProperty);
                    break;
                case HeadShaProperty:
                    headSha = ReadString(ref reader, HeadShaProperty);
                    break;
                case ReasonProperty:
                    reason = ReadString(ref reader, ReasonProperty);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return kind switch
        {
            UpToDateToken => new BranchRebaseOutcome.UpToDate(),
            CleanToken => new BranchRebaseOutcome.Clean(),
            RebasedToken when CommitSha.TryFrom(headSha, out CommitSha head) => new BranchRebaseOutcome.Rebased(head),
            RebasedToken => throw new JsonException($"A '{RebasedToken}' outcome needs a commit SHA in '{HeadShaProperty}'."),
            ConflictToken => new BranchRebaseOutcome.Conflict(),
            StaleHeadToken => new BranchRebaseOutcome.StaleHead(),
            ForcePushProtectedToken => new BranchRebaseOutcome.ForcePushProtected(),
            AlreadyUpstreamToken => new BranchRebaseOutcome.AlreadyUpstream(),
            NotFoundToken => new BranchRebaseOutcome.NotFound(),
            PermissionDeniedToken => new BranchRebaseOutcome.PermissionDenied(),
            TransientToken when reason is not null => new BranchRebaseOutcome.Transient(reason),
            TransientToken => throw new JsonException($"A '{TransientToken}' outcome needs a '{ReasonProperty}'."),
            _ => throw new JsonException($"Unknown branch rebase outcome kind '{kind}'."),
        };
    }

    public override void Write(
        Utf8JsonWriter writer,
        BranchRebaseOutcome value,
        JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        writer.WriteStartObject();
        writer.WriteString(KindProperty, KindOf(value));

        switch (value)
        {
            case BranchRebaseOutcome.Rebased rebased:
                writer.WriteString(HeadShaProperty, rebased.HeadSha.Value);
                break;
            case BranchRebaseOutcome.Transient transient:
                writer.WriteString(ReasonProperty, transient.Reason);
                break;
        }

        writer.WriteEndObject();
    }

    private static string KindOf(BranchRebaseOutcome value) => value switch
    {
        BranchRebaseOutcome.UpToDate => UpToDateToken,
        BranchRebaseOutcome.Clean => CleanToken,
        BranchRebaseOutcome.Rebased => RebasedToken,
        BranchRebaseOutcome.Conflict => ConflictToken,
        BranchRebaseOutcome.StaleHead => StaleHeadToken,
        BranchRebaseOutcome.ForcePushProtected => ForcePushProtectedToken,
        BranchRebaseOutcome.AlreadyUpstream => AlreadyUpstreamToken,
        BranchRebaseOutcome.NotFound => NotFoundToken,
        BranchRebaseOutcome.PermissionDenied => PermissionDeniedToken,
        BranchRebaseOutcome.Transient => TransientToken,
        _ => throw new JsonException($"Unknown {nameof(BranchRebaseOutcome)} variant {value.GetType().Name}."),
    };

    private static string ReadString(ref Utf8JsonReader reader, string property) =>
        reader.TokenType == JsonTokenType.String
            ? reader.GetString()!
            : throw new JsonException($"Expected a JSON string for '{property}' but got {reader.TokenType}.");
}
