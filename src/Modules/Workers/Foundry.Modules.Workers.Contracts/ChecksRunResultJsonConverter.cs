using System.Text.Json;
using System.Text.Json.Serialization;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// Writes a <see cref="ChecksRunResult"/> as <c>{"kind":"&lt;token&gt;"}</c>, with <c>exitCode</c> for <c>failed</c>
/// (absent when the run timed out) and <c>fault</c> for <c>could_not_run</c>, so a stored result and a queued outbox
/// payload stay readable whatever the variant's CLR name.
/// </summary>
public sealed class ChecksRunResultJsonConverter : JsonConverter<ChecksRunResult>
{
    public const string PassedToken = "passed";
    public const string FailedToken = "failed";
    public const string CouldNotRunToken = "could_not_run";
    public const string NoChecksScriptToken = "no_checks_script";

    private const string KindProperty = "kind";
    private const string ExitCodeProperty = "exitCode";
    private const string FaultProperty = "fault";

    private static readonly Dictionary<ChecksRunFault, string> FaultTokens = new()
    {
        [ChecksRunFault.CommandNotFound] = "command_not_found",
        [ChecksRunFault.OutOfMemory] = "out_of_memory",
        [ChecksRunFault.ContainerFailed] = "container_failed",
        [ChecksRunFault.BundleFailed] = "bundle_failed",
        [ChecksRunFault.SetupFailed] = "setup_failed",
        [ChecksRunFault.DaemonFailed] = "daemon_failed",
        [ChecksRunFault.NoResult] = "no_result",
    };

    public override ChecksRunResult Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"Expected a JSON object for {nameof(ChecksRunResult)} but got {root.ValueKind}.");
        }

        string? kind = StringOf(root, KindProperty);

        return kind switch
        {
            PassedToken => new ChecksRunResult.Passed(),
            FailedToken => new ChecksRunResult.Failed(ExitCodeOf(root)),
            CouldNotRunToken => new ChecksRunResult.CouldNotRun(FaultOf(StringOf(root, FaultProperty))),
            NoChecksScriptToken => new ChecksRunResult.NoChecksScript(),
            _ => throw new JsonException($"Unknown checks run result kind '{kind}'."),
        };
    }

    public override void Write(Utf8JsonWriter writer, ChecksRunResult value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        writer.WriteStartObject();

        switch (value)
        {
            case ChecksRunResult.Passed:
                writer.WriteString(KindProperty, PassedToken);
                break;
            case ChecksRunResult.Failed failed:
                writer.WriteString(KindProperty, FailedToken);
                if (failed.ExitCode is { } exitCode)
                {
                    writer.WriteNumber(ExitCodeProperty, exitCode);
                }

                break;
            case ChecksRunResult.CouldNotRun couldNotRun:
                writer.WriteString(KindProperty, CouldNotRunToken);
                writer.WriteString(FaultProperty, FaultTokens[couldNotRun.Fault]);
                break;
            case ChecksRunResult.NoChecksScript:
                writer.WriteString(KindProperty, NoChecksScriptToken);
                break;
            default:
                throw new JsonException($"Unknown {nameof(ChecksRunResult)} variant {value.GetType().Name}.");
        }

        writer.WriteEndObject();
    }

    private static int? ExitCodeOf(JsonElement root)
    {
        if (!root.TryGetProperty(ExitCodeProperty, out JsonElement exitCode))
        {
            return null;
        }

        return exitCode.ValueKind == JsonValueKind.Number && exitCode.TryGetInt32(out int value)
            ? value
            : throw new JsonException($"A '{FailedToken}' result's '{ExitCodeProperty}' must be an integer.");
    }

    private static ChecksRunFault FaultOf(string? token)
    {
        foreach ((ChecksRunFault fault, string faultToken) in FaultTokens)
        {
            if (string.Equals(faultToken, token, StringComparison.Ordinal))
            {
                return fault;
            }
        }

        throw new JsonException($"Unknown checks run fault '{token}'.");
    }

    private static string? StringOf(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
