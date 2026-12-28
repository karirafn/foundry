using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// Writes a <see cref="RevertedFilesRestoreOutcome"/> as <c>{"kind":"&lt;token&gt;"}</c> with <c>head</c> and
/// <c>files</c> for <c>pushed</c>, <c>reasons</c> (each <c>{"reason","path"}</c>) for <c>refused</c> and <c>detail</c>
/// for <c>failed</c>, so a stored outcome and a queued outbox payload stay readable whatever the variant's CLR name.
/// </summary>
public sealed class RevertedFilesRestoreOutcomeJsonConverter : JsonConverter<RevertedFilesRestoreOutcome>
{
    public const string PushedToken = "pushed";
    public const string RefusedToken = "refused";
    public const string FailedToken = "failed";

    public const string BlobUnreachableToken = "blob_unreachable";
    public const string PathChangedToken = "path_changed";
    public const string StaleHeadToken = "stale_head";

    private const string KindProperty = "kind";
    private const string HeadProperty = "head";
    private const string FilesProperty = "files";
    private const string ReasonsProperty = "reasons";
    private const string ReasonProperty = "reason";
    private const string PathProperty = "path";
    private const string DetailProperty = "detail";

    public override RevertedFilesRestoreOutcome Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException(
                $"Expected a JSON object for {nameof(RevertedFilesRestoreOutcome)} but got {root.ValueKind}.");
        }

        string? kind = StringOf(root, KindProperty);

        return kind switch
        {
            PushedToken when CommitSha.TryFrom(StringOf(root, HeadProperty), out CommitSha head)
                && root.TryGetProperty(FilesProperty, out JsonElement files)
                && files.ValueKind == JsonValueKind.Number =>
                new RevertedFilesRestoreOutcome.Pushed(head, files.GetInt32()),
            PushedToken => throw new JsonException($"A '{PushedToken}' outcome needs a commit SHA in '{HeadProperty}' and a '{FilesProperty}' count."),
            RefusedToken when root.TryGetProperty(ReasonsProperty, out JsonElement reasons)
                && reasons.ValueKind == JsonValueKind.Array =>
                new RevertedFilesRestoreOutcome.Refused([.. reasons.EnumerateArray().Select(ReadRefusal)]),
            RefusedToken => throw new JsonException($"A '{RefusedToken}' outcome needs a '{ReasonsProperty}' array."),
            FailedToken when StringOf(root, DetailProperty) is { } detail => new RevertedFilesRestoreOutcome.Failed(detail),
            FailedToken => throw new JsonException($"A '{FailedToken}' outcome needs a '{DetailProperty}'."),
            _ => throw new JsonException($"Unknown reverted-files restore outcome kind '{kind}'."),
        };
    }

    public override void Write(
        Utf8JsonWriter writer,
        RevertedFilesRestoreOutcome value,
        JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        writer.WriteStartObject();

        switch (value)
        {
            case RevertedFilesRestoreOutcome.Pushed pushed:
                writer.WriteString(KindProperty, PushedToken);
                writer.WriteString(HeadProperty, pushed.Head.Value);
                writer.WriteNumber(FilesProperty, pushed.Files);
                break;
            case RevertedFilesRestoreOutcome.Refused refused:
                writer.WriteString(KindProperty, RefusedToken);
                writer.WriteStartArray(ReasonsProperty);
                foreach (RevertedFileRestoreRefusal refusal in refused.Reasons)
                {
                    writer.WriteStartObject();
                    writer.WriteString(ReasonProperty, TokenOf(refusal.Reason));
                    if (refusal.Path is { } path)
                    {
                        writer.WriteString(PathProperty, path);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                break;
            case RevertedFilesRestoreOutcome.Failed failed:
                writer.WriteString(KindProperty, FailedToken);
                writer.WriteString(DetailProperty, failed.Detail);
                break;
            default:
                throw new JsonException($"Unknown {nameof(RevertedFilesRestoreOutcome)} variant {value.GetType().Name}.");
        }

        writer.WriteEndObject();
    }

    /// <summary>The wire token of <paramref name="reason"/>, as the Publisher prints it.</summary>
    public static string TokenOf(RevertedFileRestoreRefusalReason reason) => reason switch
    {
        RevertedFileRestoreRefusalReason.BlobUnreachable => BlobUnreachableToken,
        RevertedFileRestoreRefusalReason.PathChanged => PathChangedToken,
        RevertedFileRestoreRefusalReason.StaleHead => StaleHeadToken,
        _ => throw new JsonException($"Unknown {nameof(RevertedFileRestoreRefusalReason)} {reason}."),
    };

    private static RevertedFileRestoreRefusal ReadRefusal(JsonElement element)
    {
        RevertedFileRestoreRefusalReason reason = StringOf(element, ReasonProperty) switch
        {
            BlobUnreachableToken => RevertedFileRestoreRefusalReason.BlobUnreachable,
            PathChangedToken => RevertedFileRestoreRefusalReason.PathChanged,
            StaleHeadToken => RevertedFileRestoreRefusalReason.StaleHead,
            string other => throw new JsonException($"Unknown restore refusal reason '{other}'."),
            null => throw new JsonException($"A refusal needs a '{ReasonProperty}'."),
        };

        return new RevertedFileRestoreRefusal(reason, StringOf(element, PathProperty));
    }

    private static string? StringOf(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
}
