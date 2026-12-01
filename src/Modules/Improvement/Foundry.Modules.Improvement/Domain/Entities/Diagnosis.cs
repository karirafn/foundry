using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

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

    public DiagnosisCategory Category { get; private set; }

    public string Summary { get; private set; } = string.Empty;

    public IReadOnlyList<EvidenceSnapshot> Evidence { get; private set; } = [];

    /// <summary>The friction the postmortem run reported, as <c>category: note</c> lines.</summary>
    public IReadOnlyList<string> Friction { get; private set; } = [];

    public DateTimeOffset DiagnosedAt { get; private set; }

    /// <summary>
    /// Records a diagnosis with a snapshot of each cited entry. Every cited id must be one of
    /// <paramref name="suppliedEntries"/>, since a diagnosis rests only on facts code gave the run.
    /// </summary>
    public static Result<Diagnosis> Record(
        Guid issueId,
        Guid workerRunId,
        string category,
        string summary,
        IReadOnlyList<string> evidenceIds,
        IReadOnlyList<MetricEntry> suppliedEntries,
        IReadOnlyList<string> friction,
        DateTimeOffset diagnosedAt)
    {
        ArgumentNullException.ThrowIfNull(evidenceIds);
        ArgumentNullException.ThrowIfNull(suppliedEntries);
        ArgumentNullException.ThrowIfNull(friction);

        if (DiagnosisCategoryTokens.Table.FromToken(category) is not { } parsedCategory)
        {
            return Result<Diagnosis>.Fail(new Error("Improvement.UnknownDiagnosisCategory", $"'{category}' is not a diagnosis category."));
        }

        if (string.IsNullOrWhiteSpace(summary) || summary.Length > SummaryMaxLength)
        {
            return Result<Diagnosis>.Fail(new Error(
                "Improvement.InvalidDiagnosisSummary",
                $"A diagnosis summary holds 1 to {SummaryMaxLength} characters."));
        }

        HashSet<string> cited = [.. evidenceIds.Select(id => id.Trim())];
        HashSet<string> supplied = [.. suppliedEntries.Select(entry => entry.Id.Value)];

        if (cited.Count == 0)
        {
            return Result<Diagnosis>.Fail(new Error("Improvement.UncitedDiagnosis", "A diagnosis cites at least one supplied fact."));
        }

        if (cited.FirstOrDefault(id => !supplied.Contains(id)) is { } unknown)
        {
            return Result<Diagnosis>.Fail(new Error(
                "Improvement.UnknownDiagnosisEvidence",
                $"The diagnosis cites '{unknown}', a fact the run was not given."));
        }

        return Result<Diagnosis>.Ok(new Diagnosis
        {
            Id = Guid.CreateVersion7(),
            IssueId = issueId,
            WorkerRunId = workerRunId,
            Category = parsedCategory,
            Summary = summary,
            Evidence = [.. suppliedEntries
                .Where(entry => cited.Contains(entry.Id.Value))
                .Select(entry => EvidenceSnapshot.Of(entry, SuggestionTarget.From(entry.RepositoryId)))],
            Friction = [.. friction],
            DiagnosedAt = diagnosedAt,
        });
    }
}
