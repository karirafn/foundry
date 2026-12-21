using System.Diagnostics;
using System.Globalization;
using System.Text;

using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

internal static partial class SystemPromptBuilder
{
    internal const string GateRevertedFilesHeading = "## Files the diff gate reverted on this issue";

    // A revision run cannot see what earlier runs lost to the gate except through the revert commit, so a run that
    // missed it re-adds the file and the gate reverts it again on every round.
    internal const string GateRevertedFilesUseText =
        "Foundry's diff gate reverted the files below in earlier runs of this issue. Never commit these files again. "
        + "Carry the `attention` item `- [ ] A person commits <path> before merge` for each one that the issue still needs.";

    /// <summary>Lists each file with why the gate reverted it; each path is XML-encoded, as it is data a run wrote.</summary>
    internal static string RenderGateRevertedFiles(IReadOnlyList<RevertedFile> files)
    {
        StringBuilder sb = new();
        sb.Append(GateRevertedFilesHeading).Append("\n\n").Append(GateRevertedFilesUseText).Append("\n\n");
        sb.AppendJoin('\n', files.Select(file => $"- {EncodeForXmlData(file.Path)} ({ReasonText(file.Reason)})"));
        return sb.ToString();
    }

    private static string ReasonText(RevertedFileReason reason) => reason switch
    {
        RevertedFileReason.Binary => "binary",
        RevertedFileReason.Oversized =>
            $"larger than {(DiffGateMaxFileBytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture)} MiB",
        _ => throw new UnreachableException($"Unhandled RevertedFileReason: {reason}"),
    };
}
