using Foundry.Shared;

namespace Foundry.Modules.Improvement.Contracts.Events;

/// <summary>
/// The operator asked to file a suggestion as an issue on <paramref name="RepositoryId"/>, with the text they confirmed.
/// <paramref name="Labels"/> are the labels to apply when the repository has them: the trigger label and the type label.
/// The filed body ends in <see cref="MarkerFor"/>, so a redelivered request finds the issue it already filed.
/// </summary>
public sealed record SuggestionIssueRequested(
    Guid SuggestionId,
    Guid RepositoryId,
    string Title,
    string Body,
    IReadOnlyList<string> Labels) : IIntegrationEvent
{
    public const string TriggerLabel = "foundry";

    /// <summary>The hidden marker that names the suggestion an issue was filed from.</summary>
    public static string MarkerFor(Guid suggestionId) => $"<!-- foundry-suggestion:{suggestionId} -->";
}
