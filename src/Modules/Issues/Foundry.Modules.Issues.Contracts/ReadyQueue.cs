namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// The dispatch queue a ready stay waited in, named by the claim that ended it: a triage claim, an implement claim
/// (a fresh, continuation or revision run) or a review claim.
/// </summary>
// CA1711 suppressed: "Queue" names the dispatch queue a stay waited in, not a Queue collection type.
#pragma warning disable CA1711
public enum ReadyQueue
#pragma warning restore CA1711
{
    Triage,
    Implement,
    Review,
}
