namespace Foundry.Modules.Improvement.Contracts;

/// <summary>Tells open dashboards that a suggestion changed, once the change is saved.</summary>
public interface ISuggestionBroadcaster
{
    Task BroadcastAsync(SuggestionSummary summary, CancellationToken cancellationToken);
}
