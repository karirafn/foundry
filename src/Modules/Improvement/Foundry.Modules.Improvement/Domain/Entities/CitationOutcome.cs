namespace Foundry.Modules.Improvement.Domain.Entities;

/// <summary>What citing an existing suggestion did. The last two are refusals: the citation was dropped and nothing changed.</summary>
internal enum CitationOutcome
{
    /// <summary>Recorded as a sighting that brings a new run id, so the sighting count rose.</summary>
    Counted,

    /// <summary>Recorded as a sighting with no new run id; the sighting count is unchanged.</summary>
    Recorded,

    /// <summary>A dismissed, withdrawn or stale suggestion reopened as re-raised.</summary>
    Reopened,

    /// <summary>A closed suggestion was cited without new runs that all ended after it was closed.</summary>
    EvidenceNotNewer,

    /// <summary>A closed suggestion was cited without saying why its closing reason no longer holds.</summary>
    ReRaiseReasonMissing,
}
