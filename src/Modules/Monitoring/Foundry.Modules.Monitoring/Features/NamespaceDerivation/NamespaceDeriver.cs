using System.Diagnostics;

using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.NamespaceDerivation;

internal sealed class NamespaceDeriver(
    GitHubHttpClient gitHubHttpClient,
    GitLabHttpClient gitLabHttpClient,
    ILogger<NamespaceDeriver> logger) : INamespaceDeriver
{
    public Task<NamespaceDerivationOutcome> DeriveAsync(
        Credential credential,
        CancellationToken cancellationToken)
    {
        TokenUsability usability = credential.TokenUsability;
        return usability switch
        {
            TokenUsability.Usable usable => DeriveAsync(
                credential.ApiBaseUrl,
                usable.Token,
                credential is GitLabCredential,
                cancellationToken),
            TokenUsability.Unreadable or TokenUsability.Invalid or TokenUsability.Absent =>
                Task.FromResult<NamespaceDerivationOutcome>(new NamespaceDerivationOutcome.Unavailable()),
            _ => throw new UnreachableException($"Unhandled TokenUsability variant: {usability.GetType().Name}"),
        };
    }

    public async Task<NamespaceDerivationOutcome> DeriveAsync(
        Uri apiBaseUrl,
        string token,
        bool isGitLab,
        CancellationToken cancellationToken)
    {
        try
        {
            Result<IReadOnlyList<ProviderRepository>> listResult = isGitLab
                ? await gitLabHttpClient.ListRepositoriesAsync(
                    apiBaseUrl,
                    token,
                    cancellationToken)
                : await gitHubHttpClient.ListRepositoriesAsync(
                    apiBaseUrl,
                    token,
                    cancellationToken);

            if (listResult is not Result<IReadOnlyList<ProviderRepository>>.Success listSuccess)
            {
                return new NamespaceDerivationOutcome.Unavailable();
            }

            IReadOnlyList<ProviderRepository> allRepos = listSuccess.Value;

            if (!isGitLab)
            {
                return await DeriveFromFirstReachedRepositoryAsync(apiBaseUrl, token, allRepos, cancellationToken);
            }

            IReadOnlyList<ProviderRepository> writableRepos = allRepos
                .Where(r => r.CanPush)
                .ToList();
            return new NamespaceDerivationOutcome.Derived(
                NamespaceDerivation.FromWritableRepositories(allRepos),
                writableRepos);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "Namespace derivation failed for base URL {ApiBaseUrl}; treating as unavailable.",
                apiBaseUrl);
            return new NamespaceDerivationOutcome.Unavailable();
        }
    }

    // GitHub's listing reports the user's access, not the token's: a fine-grained token reads every public
    // repository and is bound to one resource owner (ADR 0139), so only a repository the token reaches names it.
    private async Task<NamespaceDerivationOutcome> DeriveFromFirstReachedRepositoryAsync(
        Uri apiBaseUrl,
        string token,
        IReadOnlyList<ProviderRepository> repositories,
        CancellationToken cancellationToken)
    {
        foreach (ProviderRepository repository in repositories.Where(r => r.CanPush))
        {
            if (RepositorySlug.Create(repository.Slug) is not Result<RepositorySlug>.Success { Value: RepositorySlug slug })
            {
                continue;
            }

            if (Namespace.Create(slug.Owner) is not Result<Namespace>.Success { Value: Namespace owner })
            {
                continue;
            }

            Result<bool> reach = await gitHubHttpClient.ReachesRepositoryAsync(apiBaseUrl, slug, token, cancellationToken);

            switch (reach)
            {
                case Result<bool>.Failure:
                    return new NamespaceDerivationOutcome.Unavailable();
                case Result<bool>.Success { Value: true }:
                    return new NamespaceDerivationOutcome.Derived([owner], [repository]);
            }
        }

        return new NamespaceDerivationOutcome.Derived([], []);
    }
}
