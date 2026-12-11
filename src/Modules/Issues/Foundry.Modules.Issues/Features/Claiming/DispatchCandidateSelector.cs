using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Issues.Features.Claiming;

/// <summary>
/// Selects the best <see cref="DispatchCandidate"/> from all claimable issues and waiting post-mortems across eligible
/// repositories, applying the started-first <see cref="DispatchOrderKey"/> (ADR 0141), capacity-aware ordering (ADR 0074)
/// and per-repository dispatch-info memoization. A waiting post-mortem that ranks first wins the slot as
/// <see cref="SelectionOutcome.PostmortemGranted"/>; it is not blocker-gated, because its issue is finished. Each fresh,
/// triage, revision and continuation candidate is re-checked by
/// <see cref="ClaimTimeRecheck"/> before it is selected; a candidate that gained a blocker, or a Fresh candidate whose
/// branch already had work and was requeued as a Continuation, has left the queue, so the capacity-aware order is
/// re-walked without it. Repositories on a paused provider host
/// (<see cref="DispatchPauseState.PausedHosts"/>), and while the package proxy is paused
/// (<see cref="DispatchPauseState.PackageProxyPause"/>) repositories that declare Package Sources, are dropped before any
/// candidate is considered. A waiting post-mortem whose finished issue or repository is gone is granted only when nothing
/// else can take the slot, so the Workers module drops it.
/// </summary>
internal sealed class DispatchCandidateSelector(
    DbContext db,
    IRepositoryDispatchQueries repositoryDispatchQueries,
    IRepositoryEligibilityQuery repositoryEligibilityQuery,
    InFlightWorkerCountQuery inFlightWorkerCountQuery,
    ClaimTimeRecheck claimTimeRecheck,
    IDispatchPauseQueries dispatchPauseQueries,
    IPendingPostmortemQueries pendingPostmortemQueries,
    ILogger<DispatchCandidateSelector> logger)
{
    private readonly DispatchableRepositories _dispatchableRepositories =
        new(db, repositoryEligibilityQuery, dispatchPauseQueries);

    public async Task<SelectionOutcome> SelectAsync(CancellationToken cancellationToken)
    {
        WaitingPostmortems postmortems = await LoadWaitingPostmortemsAsync(cancellationToken);

        DispatchableRepositoriesOutcome dispatchable = await _dispatchableRepositories.ResolveAsync(
            postmortems.RepositoryIds,
            cancellationToken);

        if (dispatchable is DispatchableRepositoriesOutcome.NoEligibleRepositories)
        {
            return await OrGoneAsync(new SelectionOutcome.NoEligibleRepositories(), postmortems, cancellationToken);
        }

        if (dispatchable is DispatchableRepositoriesOutcome.AllPaused paused)
        {
            logger.LogDebug(
                "Every repository with queued work is on a paused provider host ({PausedHosts}) or held by the package-proxy pause ({PackageProxyPaused}); nothing to claim.",
                string.Join(", ", paused.PauseState.PausedHosts.Select(h => h.Host)),
                paused.PauseState.PackageProxyPause is not null);
            return await OrGoneAsync(new SelectionOutcome.NoCandidates(), postmortems, cancellationToken);
        }

        if (dispatchable is not DispatchableRepositoriesOutcome.Dispatchable { Repositories: { } eligibleRepos })
        {
            return await OrGoneAsync(new SelectionOutcome.NoCandidates(), postmortems, cancellationToken);
        }

        List<MonitoredRepositoryId> eligibleIds = eligibleRepos
            .Select(r => MonitoredRepositoryId.From(r.Id))
            .ToList();

        List<QueuedIssue> candidates = await db.Set<QueuedIssue>()
            .Where(c => eligibleIds.Contains(c.MonitoredRepositoryId))
            .ToListAsync(cancellationToken);

        IReadOnlyDictionary<MonitoredRepositoryId, int> inFlightCounts =
            await inFlightWorkerCountQuery.GetCountsAsync(cancellationToken);

        DispatchHeadroom headroom = DispatchHeadroom.ForClaim(eligibleRepos, inFlightCounts);

        Dictionary<MonitoredRepositoryId, int> positionByRepo = eligibleRepos
            .ToDictionary(r => MonitoredRepositoryId.From(r.Id), r => r.Position);

        List<(IDispatchOrderCandidate Issue, DispatchOrderKey Key)> keyedCandidates =
        [
            .. candidates.Select(c => ((IDispatchOrderCandidate)c, DispatchOrderKey.For(c, positionByRepo[c.MonitoredRepositoryId]))),
            .. postmortems.Candidates
                .Where(p => positionByRepo.ContainsKey(p.MonitoredRepositoryId))
                .Select(p => ((IDispatchOrderCandidate)p, p.KeyAt(positionByRepo[p.MonitoredRepositoryId]))),
        ];

        IReadOnlyList<IDispatchOrderCandidate> ordered = CapacityAwareDispatchOrder.Order(keyedCandidates, headroom);

        if (ordered.Count == 0)
        {
            return await OrGoneAsync(new SelectionOutcome.AllRepositoriesSaturated(), postmortems, cancellationToken);
        }

        Dictionary<MonitoredRepositoryId, RepositoryDispatchInfo?> dispatchInfoCache = [];
        HashSet<QueuedIssue> skippedCandidates = [];
        int unresolvable = 0;
        int blocked = 0;
        int readFailed = 0;
        int branchAdopted = 0;
        bool reordered;

        do
        {
            reordered = false;

            foreach (IDispatchOrderCandidate ranked in ordered)
            {
                if (ranked is WaitingPostmortemCandidate postmortem)
                {
                    return new SelectionOutcome.PostmortemGranted(postmortem.FinishedIssue.Id);
                }

                if (ranked is not QueuedIssue candidate || skippedCandidates.Contains(candidate))
                {
                    continue;
                }

                MonitoredRepositoryId repoId = candidate.MonitoredRepositoryId;

                if (!dispatchInfoCache.TryGetValue(repoId, out RepositoryDispatchInfo? dispatchInfo))
                {
                    dispatchInfo = await repositoryDispatchQueries.GetDispatchInfoAsync(repoId, cancellationToken);
                    dispatchInfoCache[repoId] = dispatchInfo;
                }

                if (dispatchInfo is null)
                {
                    skippedCandidates.Add(candidate);
                    unresolvable++;
                    continue;
                }

                // Claim-time blocker re-check: the recorded BlockedBy may predate a blocker added
                // on the provider (GitLab sends no webhook for issue links), so re-read it live. An issue with open
                // blockers starts no run (ADR 0102): fresh work, triage, and revisions and continuations on an existing
                // branch or pull request whatever their trigger, so every path into those queues meets this gate. It
                // also covers an issue created with blockers before its first dependency pass. A queued review is not
                // gated: the code-owned pipeline is never interrupted by a blocker. A fresh candidate whose branch
                // already has work is requeued as a continuation on it, which the next pass re-checks.
                if (candidate is FreshQueuedIssue or TriageQueuedIssue or RevisionQueuedIssue or ContinuationQueuedIssue)
                {
                    ClaimTimeRecheckOutcome check = await claimTimeRecheck.CheckAsync(candidate, cancellationToken);

                    if (check == ClaimTimeRecheckOutcome.ReadFailed)
                    {
                        // No state change on a failed read: the candidate stays queued and the
                        // next dispatch tick retries it.
                        skippedCandidates.Add(candidate);
                        readFailed++;
                        continue;
                    }

                    if (check is ClaimTimeRecheckOutcome.Blocked or ClaimTimeRecheckOutcome.BranchHasWork)
                    {
                        // The issue has left the queue it was selected from (blocked, or requeued as a Continuation that a
                        // later pass picks up), so re-walk the capacity-aware order without it: the next same-repository
                        // issue may only now fit within the repository's headroom.
                        if (check == ClaimTimeRecheckOutcome.Blocked)
                        {
                            blocked++;
                        }
                        else
                        {
                            branchAdopted++;
                        }

                        keyedCandidates.RemoveAll(k => ReferenceEquals(k.Issue, candidate));
                        ordered = CapacityAwareDispatchOrder.Order(keyedCandidates, headroom);
                        reordered = true;
                        break;
                    }
                }

                return new SelectionOutcome.Selected(new DispatchCandidate(candidate, dispatchInfo));
            }
        }
        while (reordered);

        if (blocked == 0 && readFailed == 0 && branchAdopted == 0)
        {
            return await OrGoneAsync(new SelectionOutcome.AllCandidatesUnresolvable(unresolvable), postmortems, cancellationToken);
        }

        return await OrGoneAsync(
            new SelectionOutcome.AllCandidatesSkipped(unresolvable, blocked, readFailed, branchAdopted),
            postmortems,
            cancellationToken);
    }

    private async Task<WaitingPostmortems> LoadWaitingPostmortemsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<WaitingPostmortem> waiting = await pendingPostmortemQueries.GetWaitingPostmortemsAsync(cancellationToken);

        if (waiting.Count == 0)
        {
            return new WaitingPostmortems([], []);
        }

        List<IssueId> issueIds = waiting.Select(w => IssueId.From(w.IssueId)).Distinct().ToList();
        Dictionary<IssueId, Issue> issues = await db.Set<Issue>()
            .AsNoTracking()
            .Where(i => issueIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, cancellationToken);

        List<WaitingPostmortemCandidate> candidates = [];
        List<IssueId> goneIssueIds = [];

        foreach (WaitingPostmortem post in waiting)
        {
            if (issues.TryGetValue(IssueId.From(post.IssueId), out Issue? issue))
            {
                candidates.Add(new WaitingPostmortemCandidate(issue, post.RequestedAt));
            }
            else
            {
                goneIssueIds.Add(IssueId.From(post.IssueId));
            }
        }

        return new WaitingPostmortems(candidates, goneIssueIds);
    }

    // A post-mortem whose issue or repository is gone can never rank, so it takes only a slot nothing else claims: the
    // grant lets the Workers module drop its waiting row. The repository is gone when its dispatch info no longer resolves.
    private async Task<SelectionOutcome> OrGoneAsync(
        SelectionOutcome nothingClaimable,
        WaitingPostmortems postmortems,
        CancellationToken cancellationToken)
    {
        if (postmortems.GoneIssueIds.Count > 0)
        {
            return new SelectionOutcome.PostmortemGranted(postmortems.GoneIssueIds[0]);
        }

        foreach (WaitingPostmortemCandidate candidate in postmortems.Candidates)
        {
            if (await repositoryDispatchQueries.GetDispatchInfoAsync(candidate.MonitoredRepositoryId, cancellationToken) is null)
            {
                return new SelectionOutcome.PostmortemGranted(candidate.FinishedIssue.Id);
            }
        }

        return nothingClaimable;
    }

    private sealed record WaitingPostmortems(
        IReadOnlyList<WaitingPostmortemCandidate> Candidates,
        IReadOnlyList<IssueId> GoneIssueIds)
    {
        public IReadOnlyCollection<MonitoredRepositoryId> RepositoryIds =>
            [.. Candidates.Select(c => c.MonitoredRepositoryId).Distinct()];
    }
}
