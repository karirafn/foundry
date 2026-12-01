using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// A postmortem run exited 0 with a schema-valid verdict. Published instead of <see cref="WorkerRunCompleted"/>: the run
/// never claimed <paramref name="IssueId"/>, so the issue keeps its state. <paramref name="Facts"/> are the facts the run
/// was supplied, in input order, which the verdict's evidence ids cite.
/// </summary>
/// <param name="RepositoryId">The finished issue's monitored repository, the target of a <c>repository</c> suggestion.</param>
public sealed record PostmortemRunCompleted(
    Guid IssueId,
    WorkerRunId WorkerRunId,
    Guid RepositoryId,
    PostmortemDiagnosis Diagnosis,
    PostmortemSuggestion? Suggestion,
    IReadOnlyList<PostmortemFact> Facts,
    DateTimeOffset CompletedAt) : IIntegrationEvent;

/// <summary>A postmortem's verdict on why the runs went badly, with the friction the role itself reported.</summary>
public sealed record PostmortemDiagnosis(
    string Category,
    string Summary,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<PostmortemFriction> Friction);

/// <summary>One friction item, as its category token and note.</summary>
public sealed record PostmortemFriction(string Category, string Note);

/// <summary>The one suggestion a postmortem may propose, as the role returned it; the Improvement intake checks it.</summary>
public sealed record PostmortemSuggestion(
    bool TargetsRepository,
    string Title,
    string Summary,
    string Change,
    IReadOnlyList<string> AcceptanceCriteria,
    string Type,
    int Benefit,
    string Effort,
    string Confidence,
    IReadOnlyList<string> Evidence);

/// <summary>
/// One code-computed fact a postmortem was given: its short id (<c>i1</c>, <c>i2</c>, ...), its one-line description, a
/// value when it is numeric, and the run behind it.
/// </summary>
public sealed record PostmortemFact(string Id, string Definition, decimal? Value, IReadOnlyList<Guid> RunIds);
