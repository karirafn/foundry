using System.Globalization;
using System.Text;
using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared.Infrastructure.Docker;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

/// <summary>
/// A pipeline's results laid out as a run's input files (ADR 0138): <c>pipeline.json</c> with the pipeline's page, its
/// commit and every job, and one file per read log excerpt, <c>&lt;n&gt;-&lt;slug&gt;.log</c> for the job at 1-based
/// position <c>n</c>. Built per dispatch; the files are uploaded into the run's Hand-off volume.
/// </summary>
internal sealed class PipelineInput
{
    /// <summary>Where a review run finds the pipeline: inside <c>/handoff/in/review</c>, the one directory it may read (ADR 0114).</summary>
    public const string ReviewDirectory = "/handoff/in/review/pipeline";

    /// <summary>Where a revision run finds the pipeline: inside the Hand-off volume, never in the checkout it could commit.</summary>
    public const string RevisionDirectory = "/handoff/in/pipeline";

    public const string ManifestFileName = "pipeline.json";

    internal static readonly string OmittedByCapNote =
        $"omitted: cap of {PipelineJobLogResult.MaxExcerptsPerPipeline.ToString(CultureInfo.InvariantCulture)} reached";

    internal const string UnreadableLogNote = "could not be read";

    // The worker image's node user (node:24-bookworm-slim), which the entrypoint drops to before claude starts.
    private const int WorkerUid = 1000;
    private const int DirectoryMode = 0b111_101_101;
    private const int FileMode = 0b110_100_100;
    private const int MaxSlugLength = 40;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IReadOnlyList<string?> _excerptFiles;

    private PipelineInput(PipelineFacts facts, string directory, IReadOnlyList<string?> excerptFiles, IReadOnlyList<ContainerFile> files)
    {
        Facts = facts;
        Directory = directory;
        _excerptFiles = excerptFiles;
        Files = files;
    }

    public PipelineFacts Facts { get; }

    public string Directory { get; }

    /// <summary>The directory, manifest and excerpt files to upload; empty when the pipeline could not be read.</summary>
    public IReadOnlyList<ContainerFile> Files { get; }

    public string ManifestPath => $"{Directory}/{ManifestFileName}";

    public static PipelineInput From(PipelineFacts facts, string directory)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        if (facts is not PipelineFacts.Read read)
        {
            return new PipelineInput(facts, directory, [], []);
        }

        List<string?> excerptFiles = [];
        List<ContainerFile> files = [new ContainerFile.Directory(directory, WorkerUid, WorkerUid, DirectoryMode)];

        for (int i = 0; i < read.Jobs.Count; i++)
        {
            PipelineJob job = read.Jobs[i];

            if (job.Log is not PipelineJobLog.Excerpt excerpt)
            {
                excerptFiles.Add(null);
                continue;
            }

            string path = string.Create(CultureInfo.InvariantCulture, $"{directory}/{i + 1}-{Slug(job.Name)}.log");
            excerptFiles.Add(path);
            files.Add(new ContainerFile.Regular(path, excerpt.Text, WorkerUid, WorkerUid, FileMode));
        }

        files.Insert(1, new ContainerFile.Regular(
            $"{directory}/{ManifestFileName}",
            Manifest(read, excerptFiles),
            WorkerUid,
            WorkerUid,
            FileMode));

        return new PipelineInput(facts, directory, excerptFiles, files);
    }

    /// <summary>The file holding the log excerpt of the job at 0-based <paramref name="index"/>, or <see langword="null"/> when none was read.</summary>
    public string? ExcerptFileOf(int index) => _excerptFiles.Count > index ? _excerptFiles[index] : null;

    /// <summary>What the run is told of a job's log: its excerpt file, or why it has none.</summary>
    public string LogCellOf(int index, PipelineJob job) => job.Log switch
    {
        PipelineJobLog.Excerpt => ExcerptFileOf(index) ?? UnreadableLogNote,
        PipelineJobLog.OmittedByCap => OmittedByCapNote,
        _ => UnreadableLogNote,
    };

    private static string Manifest(PipelineFacts.Read read, List<string?> excerptFiles) =>
        JsonSerializer.Serialize(
            new
            {
                url = read.Url,
                commit = read.Commit.Value,
                jobs = read.Jobs.Select((job, index) => new
                {
                    name = job.Name,
                    status = job.Status,
                    url = job.Url,
                    excerptFile = excerptFiles[index],
                    excerpt = job.Log switch
                    {
                        PipelineJobLog.Excerpt => (string?)null,
                        PipelineJobLog.OmittedByCap => OmittedByCapNote,
                        _ => UnreadableLogNote,
                    },
                }),
            },
            ManifestJsonOptions);

    // Job names are free text a CI file author controls, so only lower-case letters, digits and single hyphens reach a
    // file name; the position prefix keeps names unique.
    private static string Slug(string name)
    {
        StringBuilder sb = new();

        foreach (char character in name.ToLowerInvariant())
        {
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                sb.Append(character);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }

            if (sb.Length >= MaxSlugLength)
            {
                break;
            }
        }

        string slug = sb.ToString().Trim('-');
        return slug.Length > 0 ? slug : "job";
    }
}
