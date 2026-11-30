using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.AccountTokenChecks;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.WorkerReactions;

/// <summary>
/// Confirms a run's report that the provider rejected the account token with a token check of the repository's
/// covering account, as a listing refused with 401 is confirmed. When the check marks the account Invalid, the
/// repository's eligibility is evaluated again at once. An account whose token is not usable is left alone, so one
/// Invalid episode costs at most one confirming call (<see cref="Credential.TokenRecheckCooldown"/> owns the rest).
/// </summary>
[IntegrationEventHandlerIdentity("Monitoring.WorkerRunTokenRejected")]
internal sealed class WorkerRunTokenRejectedHandler(
    DbContext dbContext,
    ICredentialResolver credentialResolver,
    AccountTokenVerdicts verdicts,
    RepositoryPoller poller,
    TimeProvider timeProvider,
    ILogger<WorkerRunTokenRejectedHandler> logger)
    : IIntegrationEventHandler<WorkerRunTokenRejected>
{
    public async Task HandleAsync(WorkerRunTokenRejected @event, CancellationToken cancellationToken)
    {
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(@event.MonitoredRepositoryId);

        if (await dbContext.Set<MonitoredRepository>()
                .FirstOrDefaultAsync(r => r.Id == repositoryId, cancellationToken)
            is not MonitoredRepository repository)
        {
            logger.LogInformation(
                "Run {WorkerRunId} reported a rejected token for repository {RepositoryId}, which is not monitored.",
                @event.WorkerRunId.Value,
                @event.MonitoredRepositoryId);
            return;
        }

        Credential? credential = await credentialResolver.ResolveAsync(repository.Host, repository.Slug, cancellationToken);
        if (credential?.TokenUsability is not TokenUsability.Usable usable)
        {
            logger.LogDebug(
                "Run {WorkerRunId} reported a rejected token for repository {Slug}, whose account token is not usable.",
                @event.WorkerRunId.Value,
                repository.Slug);
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (!await verdicts.ConfirmRejectionAsync(credential, usable.Token, now, cancellationToken))
        {
            return;
        }

        await poller.RunBranchRulesStepAsync(repository, now, cancellationToken);
    }
}
