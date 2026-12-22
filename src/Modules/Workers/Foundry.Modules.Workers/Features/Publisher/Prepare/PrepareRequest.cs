using Foundry.Modules.Settings.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Publisher.Prepare;

/// <summary>
/// What Prepare fetches: the default branch always, <paramref name="RunBranch"/> for a Continuation or Revision run,
/// whose branch already holds earlier work, and <paramref name="Review"/> for a review run, whose reviewed commit is
/// bundled and diffed into the review packet (ADR 0114), or for a Checks Run, whose checked commit is bundled the same
/// way (ADR 0146). <paramref name="HandOff"/> is the worker run's or the Checks Run's volume the bundle is written to.
/// </summary>
internal sealed record PrepareRequest(
    HandOffVolume HandOff,
    Uri CloneUrl,
    string GitPat,
    BranchName? RunBranch,
    WorkerResourceLimitsSnapshot Limits,
    ReviewTarget? Review = null);
