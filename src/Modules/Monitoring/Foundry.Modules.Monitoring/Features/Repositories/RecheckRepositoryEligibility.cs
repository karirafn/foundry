using System.Diagnostics;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.NamespaceDerivation;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.PackageSources.Probing;
using Foundry.Modules.Monitoring.Features.Webhooks.Ingress;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.Repositories;

internal static class RecheckRepositoryEligibility
{
    internal sealed record Command(Guid AccountId, Guid Id) : ICommand<RepositorySummary>;

    internal sealed class Handler(
        DbContext dbContext,
        RepositoryEligibilityWarnings eligibilityWarnings,
        IRepositoryEligibilityEvaluator eligibilityEvaluator,
        INamespaceDeriver namespaceDeriver,
        IGlobalSettingsQueries globalSettingsQueries,
        ILogger<Handler> logger,
        IDomainEventDispatcher domainEventDispatcher,
        WebhookIngress? webhookIngress = null,
        PackageSourceProbing? packageSourceProbing = null) : ICommandHandler<Command, RepositorySummary>
    {
        public async Task<Result<RepositorySummary>> HandleAsync(
            Command command,
            CancellationToken cancellationToken)
        {
            CredentialId credentialId = CredentialId.From(command.AccountId);
            MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(command.Id);

            MonitoredRepository? repository = await dbContext.Set<MonitoredRepository>()
                .FirstOrDefaultAsync(r => r.Id == repositoryId, cancellationToken);

            if (repository is null)
            {
                return Result<RepositorySummary>.Fail(RepositoryErrors.NotFound(repositoryId));
            }

            Credential? credential = await dbContext.Set<Credential>()
                .Include(c => c.Namespaces)
                .FirstOrDefaultAsync(a => a.Id == credentialId, cancellationToken);

            if (credential is null)
            {
                return Result<RepositorySummary>.Fail(RepositoryErrors.AccountNotFound(credentialId));
            }

            // Refresh the credential's namespace set from the live writable-repo listing so that
            // newly-granted namespaces become covered before re-evaluating eligibility.
            await RefreshNamespacesAsync(credential, cancellationToken);

            DateTimeOffset now = DateTimeOffset.UtcNow;

            // Re-check bypasses the probe cadence: the operator may just have fixed the credential. Only this
            // action probes; the evaluator reads the stored verdicts, so polls never probe.
            if (packageSourceProbing is not null)
            {
                await packageSourceProbing.ProbeNowAsync(repository, now, cancellationToken);
            }

            await eligibilityEvaluator.EvaluateFullyAndStoreAsync(repository, now, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            await domainEventDispatcher.DispatchRepositoryEventsAsync([repository], cancellationToken);

            string providerType = credential switch
            {
                GitHubCredential => ProviderTypes.GitHub,
                GitLabCredential => ProviderTypes.GitLab,
                _ => throw new UnreachableException(),
            };

            int defaultPollIntervalSeconds = await globalSettingsQueries.GetPollIntervalSecondsAsync(cancellationToken);

            bool webhookIngressConfigured = webhookIngress is not null
                && (await webhookIngress.GetStateAsync(cancellationToken)).IsConfigured;

            IReadOnlyList<EligibilityWarningInfo> eligibilityWarningInfos =
                await eligibilityWarnings.ForAsync(repository, credential, cancellationToken);

            RepositorySummary summary = RepositoryMappings.ToSummary(
                repository,
                credential.Id.Value,
                credential.Name.Value,
                providerType,
                defaultPollIntervalSeconds,
                eligibilityWarningInfos,
                webhookIngressConfigured);

            return Result<RepositorySummary>.Ok(summary);
        }

        private async Task RefreshNamespacesAsync(Credential credential, CancellationToken cancellationToken)
        {
            NamespaceDerivationOutcome outcome = await namespaceDeriver.DeriveAsync(credential, cancellationToken);

            if (outcome is NamespaceDerivationOutcome.Derived derived)
            {
                Dictionary<string, (Guid HolderCredentialId, string HolderName)> claimedByOthers =
                    await dbContext.FindClaimedNamespacesAsync(
                        credential.Host,
                        excludingCredentialId: credential.Id.Value,
                        cancellationToken);
                HashSet<string> claimedValues = [..claimedByOthers.Keys];
                credential.SetNamespaces(derived.Namespaces, claimedValues);
            }
            else
            {
                logger.LogWarning(
                    "Namespace refresh unavailable for credential {CredentialId}; evaluating eligibility against cached namespaces.",
                    credential.Id);
            }
        }
    }

    internal static class Endpoint
    {
        public static void Map(RouteGroupBuilder group)
        {
            group.MapPost("{id:guid}/recheck", static async (
                    Guid accountId,
                    Guid id,
                    ICommandHandler<Command, RepositorySummary> handler,
                    CancellationToken cancellationToken) =>
                {
                    Command command = new(accountId, id);
                    Result<RepositorySummary> result = await handler.HandleAsync(command, cancellationToken);

                    return result.Match<Results<Ok<RepositorySummary>, ProblemHttpResult>>(
                        repository => TypedResults.Ok(repository),
                        error => error.Code switch
                        {
                            RepositoryErrors.NotFoundCode => error.ToProblem(StatusCodes.Status404NotFound),
                            RepositoryErrors.AccountNotFoundCode => error.ToProblem(StatusCodes.Status404NotFound),
                            RepositoryErrors.NoTokenCode => error.ToProblem(StatusCodes.Status422UnprocessableEntity),
                            _ => error.ToProblem(StatusCodes.Status400BadRequest),
                        });
                })
                .WithName("RecheckRepositoryEligibility")
                .WithSummary("Re-evaluates branch protection eligibility for a monitored repository")
                .Produces<RepositorySummary>(StatusCodes.Status200OK)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        }
    }
}
