using System.Text.RegularExpressions;

using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The CI pipeline of a pull request's head commit as dispatch read it from the provider (ADR 0143): every job's name,
/// status and page, with the end of each job's log, or why the pipeline could not be read. Supplied to review and
/// revision runs as input; a review's quoted log evidence is checked against it.
/// </summary>
public abstract record PipelineFacts
{
    private PipelineFacts()
    {
    }

    /// <summary>The pipeline was read: its page, the commit it ran on, and every listed job in pipeline order.</summary>
    public sealed record Read : PipelineFacts
    {
        public Read(string url, CommitSha commit, IReadOnlyList<PipelineJob> jobs)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(url);
            ArgumentException.ThrowIfNullOrEmpty(commit.Value, nameof(commit));
            ArgumentNullException.ThrowIfNull(jobs);

            Url = url;
            Commit = commit;
            Jobs = [.. jobs];
        }

        public string Url { get; }

        public CommitSha Commit { get; }

        public IReadOnlyList<PipelineJob> Jobs { get; }

        /// <summary>
        /// Whether a job named <paramref name="jobName"/> has a log excerpt containing <paramref name="quote"/> verbatim.
        /// A blank quote proves nothing, so it is never found.
        /// </summary>
        public bool HasQuote(string jobName, string quote) =>
            !string.IsNullOrWhiteSpace(quote)
            && Jobs.Any(job => string.Equals(job.Name, jobName, StringComparison.Ordinal)
                && job.Log is PipelineJobLog.Excerpt excerpt
                && excerpt.Text.Contains(quote, StringComparison.Ordinal));

        /// <summary>This pipeline with every <see cref="PipelineJobLog.Excerpt"/> replaced by <see cref="PipelineJobLog.Discarded"/>.</summary>
        public Read WithoutExcerpts() =>
            new(Url, Commit, [.. Jobs.Select(job => job.Log is PipelineJobLog.Excerpt
                ? new PipelineJob(job.Name, job.Status, job.Url, new PipelineJobLog.Discarded())
                : job)]);

        public bool Equals(Read? other) =>
            other is not null && Url == other.Url && Commit == other.Commit && Jobs.SequenceEqual(other.Jobs);

        public override int GetHashCode() => HashCode.Combine(Url, Commit, Jobs.Count);
    }

    /// <summary>The pipeline could not be read; the run proceeds without job results.</summary>
    public sealed record Unreadable : PipelineFacts
    {
        public Unreadable(string reason)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);
            Reason = reason;
        }

        public string Reason { get; }
    }
}

/// <summary>One CI job of a <see cref="PipelineFacts.Read"/> pipeline: its name, its provider status, its page, and its log.</summary>
public sealed record PipelineJob
{
    public PipelineJob(string name, string status, string? url, PipelineJobLog log)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        ArgumentNullException.ThrowIfNull(log);

        Name = name;
        Status = status;
        Url = url;
        Log = log;
    }

    public string Name { get; }

    public string Status { get; }

    public string? Url { get; }

    public PipelineJobLog Log { get; }
}

/// <summary>What a run is given of a pipeline job's log.</summary>
public abstract partial record PipelineJobLog
{
    private PipelineJobLog()
    {
    }

    /// <summary>
    /// The end of the job's log, as plain text: terminal escape sequences are removed and carriage returns become line
    /// breaks, so the file a run reads and the text a quote is checked against are the same.
    /// </summary>
    public sealed record Excerpt : PipelineJobLog
    {
        public Excerpt(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            Text = Plain(text);
        }

        public string Text { get; }
    }

    /// <summary>
    /// The log was not read because <see cref="Foundry.Modules.Monitoring.Contracts.PipelineJobLogResult.MaxExcerptsPerPipeline"/>
    /// other jobs' logs were.
    /// </summary>
    public sealed record OmittedByCap : PipelineJobLog;

    /// <summary>The provider did not return the log.</summary>
    public sealed record Unreadable : PipelineJobLog;

    /// <summary>The run was given an excerpt; its text was dropped when the run ended.</summary>
    public sealed record Discarded : PipelineJobLog;

    // GitLab traces carry ANSI colour codes and "\r\e[0K" section markers; a run reading the file sees neither as text.
    private static string Plain(string text) =>
        AnsiEscape().Replace(text, string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AnsiEscape();
}
