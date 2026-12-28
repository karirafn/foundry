using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Vetting;

using Shouldly;

namespace Foundry.IntegrationTests.Modules.Improvement;

/// <summary>Moves a suggestion through vetting the way a vetting run's verdict does.</summary>
internal static class SuggestionVetting
{
    /// <summary>Opens a suggestion in vetting with a <c>holds</c> verdict from a run of its own, clearing its events.</summary>
    public static void Uphold(Suggestion suggestion, DateTimeOffset at)
    {
        VettingVerdict holds = VettingVerdict.Parse(SuggestionVettingVerdicts.Holds, "The premise holds.", reworked: null).ValueOrThrow();
        suggestion.ApplyVettingVerdict(suggestion.CurrentVettingId!.Value, Guid.NewGuid(), holds, at).ShouldBeTrue();
        suggestion.ClearIntegrationEvents();
    }
}
