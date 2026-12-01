using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Entities;

/// <summary>
/// A postmortem's verdict on one finished issue: a cause category, a short summary, the evidence it cited as it stood
/// when cited, and the friction the postmortem run itself reported. One per postmortem run.
/// </summary>
internal sealed class Diagnosis
{
    public const int SummaryMaxLength = 300;

    // Private parameterless constructor for EF Core materialization.
    private Diagnosis()
    {
    }

    public Guid Id { get; private set; }

    public Guid IssueId { get; private set; }

    public Guid WorkerRunId { get; private set; }

    public string Category { get; private set; } = string.Empty;

    public string Summary { get; private set; } = string.Empty;

    public IReadOnlyList<EvidenceSnapshot> Evidence { get; private set; } = [];

    /// <summary>The friction the postmortem run reported, as <c>category: note</c> lines.</summary>
    public IReadOnlyList<string> Friction { get; private set; } = [];

    public DateTimeOffset DiagnosedAt { get; private set; }

    /// <summary>
    /// Records a diagnosis, keeping a snapshot of each cited entry found in <paramref name="suppliedEntries"/>; an id the
    /// run was not given is left out.
    /// </summary>
    public static Diagnosis Record(
        Guid issueId,
        Guid workerRunId,
        string category,
        string summary,
        IReadOnlyList<string> evidenceIds,
        IReadOnlyList<MetricEntry> suppliedEntries,
        IReadOnlyList<string> friction,
        DateTimeOffset diagnosedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        ArgumentNullException.ThrowIfNull(evidenceIds);
        ArgumentNullException.ThrowIfNull(suppliedEntries);
        ArgumentNullException.ThrowIfNull(friction);

        if (summary.Length > SummaryMaxLength)
        {
            throw new ArgumentException($"A diagnosis summary holds at most {SummaryMaxLength} characters.", nameof(summary));
        }

        HashSet<string> cited = [.. evidenceIds.Select(id => id.Trim())];

        return new Diagnosis
        {
            Id = Guid.CreateVersion7(),
            IssueId = issueId,
            WorkerRunId = workerRunId,
            Category = category,
            Summary = summary,
            Evidence = [.. suppliedEntries
                .Where(entry => cited.Contains(entry.Id.Value))
                .Select(entry => EvidenceSnapshot.Of(entry, SuggestionTarget.From(entry.RepositoryId)))],
            Friction = [.. friction],
            DiagnosedAt = diagnosedAt,
        };
    }
}
