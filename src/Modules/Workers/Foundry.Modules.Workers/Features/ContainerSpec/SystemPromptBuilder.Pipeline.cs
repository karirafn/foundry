using System.Globalization;
using System.Text;

using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

internal static partial class SystemPromptBuilder
{
    /// <summary>The most jobs the pipeline table lists; <c>pipeline.json</c> lists every job.</summary>
    internal const int MaxPipelineJobRows = 100;

    internal const string ReviewPipelineUseText =
        "You may answer a criterion `met` from a job's log only with `pipelineEvidence`: the job's name exactly as listed "
        + "and one line copied verbatim from its excerpt file. Foundry records the criterion `not_verifiable` when that "
        + "line is not in the excerpt.";

    internal const string RevisionPipelineUseText =
        "You may cite the pipeline URL and these job results in your verdict's `pullRequest` description, for example "
        + "in `verification`.";

    /// <summary>
    /// Renders a pipeline read at dispatch (ADR 0143): its page and commit, and a table of every job's name, status, page
    /// and log excerpt file, capped at <see cref="MaxPipelineJobRows"/> rows. Job names, statuses and URLs come from the
    /// CI configuration and the provider, so they are XML-encoded like the issue content.
    /// </summary>
    internal static string RenderPipeline(PipelineInput pipeline, string heading, string useText)
    {
        ArgumentNullException.ThrowIfNull(pipeline);

        StringBuilder sb = new();
        sb.Append(heading).Append("\n\n");

        if (pipeline.Facts is PipelineFacts.Unreadable unreadable)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"The CI pipeline could not be read ({EncodeForXmlData(unreadable.Reason)}); no job results are supplied.\n\n");
            return sb.ToString();
        }

        PipelineFacts.Read read = (PipelineFacts.Read)pipeline.Facts;

        sb.Append(CultureInfo.InvariantCulture, $"Pipeline: {EncodeForXmlData(read.Url)}\n");
        sb.Append(CultureInfo.InvariantCulture, $"Commit: {read.Commit.Value}\n\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"Every job, with the end of each read log, is in `{pipeline.ManifestPath}` and the excerpt files below. ");
        sb.Append(useText).Append("\n\n");

        if (read.Jobs.Count == 0)
        {
            sb.Append("The pipeline lists no jobs.\n\n");
            return sb.ToString();
        }

        sb.Append("<pipeline-jobs>\n| Job | Status | Page | Log excerpt |\n| --- | --- | --- | --- |\n");

        for (int i = 0; i < read.Jobs.Count && i < MaxPipelineJobRows; i++)
        {
            PipelineJob job = read.Jobs[i];
            sb.Append(CultureInfo.InvariantCulture,
                $"| {Cell(job.Name)} | {Cell(job.Status)} | {Cell(job.Url ?? "none")} | {Cell(pipeline.LogCellOf(i, job))} |\n");
        }

        sb.Append("</pipeline-jobs>\n\n");

        int omitted = read.Jobs.Count - MaxPipelineJobRows;

        if (omitted > 0)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"Note: {omitted} more job(s) were omitted from this table; `{pipeline.ManifestPath}` lists them.\n\n");
        }

        return sb.ToString();
    }

    private static string Cell(string value) => EncodeForXmlData(value).Replace("|", "\\|", StringComparison.Ordinal);
}
