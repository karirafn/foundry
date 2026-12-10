using System.Diagnostics;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Webhooks.Ingress;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.Repositories;

internal static class GetRepositories
{
    internal sealed record Query(Guid AccountId) : IQuery<IReadOnlyList<RepositorySummary>>;

    internal sealed class Handler(
        DbContext dbContext,
        RepositoryEligibilityWarnings eligibilityWarnings,
        IGlobalSettingsQueries globalSettingsQueries,
        WebhookIngress? webhookIngress = null)
        : IQueryHandler<Query, IReadOnlyList<RepositorySummary>>
    {
        public async Task<Result<IReadOnlyList<RepositorySummary>>> HandleAsync(
            Query query,
            CancellationToken cancellationToken)
        {
            CredentialId credentialId = CredentialId.From(query.AccountId);

            Credential? credential = await dbContext.Set<Credential>()
                .AsNoTracking()
                .Include(c => c.Namespaces)
                .FirstOrDefaultAsync(a => a.Id == credentialId, cancellationToken);

            if (credential is null)
            {
                return Result<IReadOnlyList<RepositorySummary>>.Ok([]);
            }

            // Load all repos for the credential's host, then filter in memory to those
            // covered by at least one of the credential's namespaces.
            List<MonitoredRepository> hostRepos = await dbContext.Set<MonitoredRepository>()
                .AsNoTracking()
                .Where(r => r.Host == credential.Host)
                .OrderBy(r => r.Position)
                .ToListAsync(cancellationToken);

            string providerType = credential switch
            {
                GitHubCredential => ProviderTypes.GitHub,
                GitLabCredential => ProviderTypes.GitLab,
                _ => throw new UnreachableException(),
            };

            // Read the global default once and reuse across all repos in the response.
            int defaultPollIntervalSeconds = await globalSettingsQueries.GetPollIntervalSecondsAsync(cancellationToken);

            bool webhookIngressConfigured = webhookIngress is not null
                && (await webhookIngress.GetStateAsync(cancellationToken)).IsConfigured;

            List<RepositorySummary> repositories = [];
            foreach (MonitoredRepository repository in hostRepos.Where(r => credential.ResolveCoveringNamespace(r.Slug) is not null))
            {
                repositories.Add(RepositoryMappings.ToSummary(
                    repository,
                    credential.Id.Value,
                    credential.Name.Value,
                    providerType,
                    defaultPollIntervalSeconds,
                    await eligibilityWarnings.ForAsync(repository, credential, cancellationToken),
                    webhookIngressConfigured));
            }

            return Result<IReadOnlyList<RepositorySummary>>.Ok(repositories);
        }
    }

    internal static class Endpoint
    {
        public static void Map(RouteGroupBuilder group)
        {
            group.MapGet(string.Empty, static async (
                    Guid accountId,
                    IQueryHandler<Query, IReadOnlyList<RepositorySummary>> handler,
                    CancellationToken cancellationToken) =>
                {
                    Result<IReadOnlyList<RepositorySummary>> result = await handler.HandleAsync(
                        new Query(accountId),
                        cancellationToken);

                    return result.Match<Results<Ok<IReadOnlyList<RepositorySummary>>, ProblemHttpResult>>(
                        repositories => TypedResults.Ok(repositories),
                        error => error.ToProblem(StatusCodes.Status400BadRequest));
                })
                .WithName("GetRepositories")
                .WithSummary("Gets all monitored repositories for an account")
                .Produces<IReadOnlyList<RepositorySummary>>()
                .ProducesProblem(StatusCodes.Status400BadRequest);
        }
    }
}
