using System.Diagnostics;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.Providers;

internal sealed class PostExitProviderQueries(
    DbContext dbContext,
    IIssueProviderFactory providerFactory,
    ICredentialResolver credentialResolver)
    : IPostExitProviderQueries,
        IWorkBranchCommands,
        IIssueBlockerQueries,
        IFailingJobLogQueries,
        IIssueContentQueries,
        ICommitAncestryQueries
{
    public async Task<Result<IReadOnlyList<int>>> GetOpenBlockersAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<IReadOnlyList<int>>.Fail(error);
        }

        // A provider created here has performed no issue listing, so GitHub answers from REST
        // rather than a listing cache — the read is live.
        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return await provider.GetDependenciesAsync(repo.Slug, issueNumber, cancellationToken);
    }

    public async Task<Result<bool>> CreateBranchAsync(
        MonitoredRepositoryId repositoryId,
        string branchName,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<bool>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return await provider.CreateBranchAsync(repo.Slug, branchName, cancellationToken);
    }

    public async Task<Result<bool>> DeleteBranchAsync(
        MonitoredRepositoryId repositoryId,
        string branchName,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<bool>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return await provider.DeleteBranchAsync(repo.Slug, branchName, cancellationToken);
    }

    public async Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
        MonitoredRepositoryId repositoryId,
        string branchName,
        CommitSha? publishedHead,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<MergeRequestByBranch>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return await provider.GetMergeRequestByBranchAsync(repo.Slug, branchName, publishedHead, cancellationToken);
    }

    public async Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
        MonitoredRepositoryId repositoryId,
        string branchName,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<BranchCommitSummary>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return await provider.GetBranchCommitSummaryAsync(repo.Slug, branchName, cancellationToken);
    }

    public async Task<Result<CiJobLog>> GetFailingJobLogAsync(
        MonitoredRepositoryId repositoryId,
        FailingCheck check,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<CiJobLog>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        Result<CiJobLookup> lookup = await provider.ResolveCiJobAsync(repo.Slug, check, cancellationToken);

        if (lookup is Result<CiJobLookup>.Failure lookupFailure)
        {
            return Result<CiJobLog>.Fail(lookupFailure.Error);
        }

        if (lookup is not Result<CiJobLookup>.Success { Value: CiJobLookup.Found found })
        {
            return Result<CiJobLog>.Ok(new CiJobLog.NotACiJob());
        }

        Result<CiJobLog.Available> log = await provider.GetJobLogAsync(repo.Slug, found.JobId, cancellationToken);
        return log switch
        {
            Result<CiJobLog.Available>.Success success => Result<CiJobLog>.Ok(success.Value),
            Result<CiJobLog.Available>.Failure failure => Result<CiJobLog>.Fail(failure.Error),
            _ => throw new UnreachableException(),
        };
    }

    public async Task<Result<CiTestReport>> GetFailingTestReportAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlyList<FailingCheck> checks,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<CiTestReport>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return Result<CiTestReport>.Ok(await provider.GetFailingTestReportAsync(repo.Slug, checks, cancellationToken));
    }

    public async Task<Result<IssueContent>> GetIssueContentAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<IssueContent>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        Result<ProviderIssueContent> content = await provider.GetIssueContentAsync(repo.Slug, issueNumber, cancellationToken);

        return content switch
        {
            Result<ProviderIssueContent>.Success success => Result<IssueContent>.Ok(new IssueContent(
                success.Value.Title,
                success.Value.Body,
                [
                    .. success.Value.Comments.Select(comment => new IssueContentComment(
                        comment.Id?.Value,
                        comment.AuthorLogin,
                        comment.Body,
                        comment.CreatedAt)),
                ],
                SpecHash.From(IssueBodyHash.OfSpec(success.Value.Body).Value))),
            Result<ProviderIssueContent>.Failure failure => Result<IssueContent>.Fail(failure.Error),
            _ => throw new UnreachableException(),
        };
    }

    public async Task<Result<string>> GetPullRequestDescriptionAsync(
        MonitoredRepositoryId repositoryId,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<string>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return await provider.GetPullRequestBodyAsync(repo.Slug, pullRequestUrl, cancellationToken);
    }

    public async Task<Result<MergeCommitLookup>> GetMergeCommitAsync(
        MonitoredRepositoryId repositoryId,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<MergeCommitLookup>.Fail(error);
        }

        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return await provider.GetMergeCommitAsync(repo.Slug, pullRequestUrl, cancellationToken);
    }

    public async Task<Result<bool>> IsAncestorAsync(
        MonitoredRepositoryId repositoryId,
        CommitSha ancestor,
        CommitSha descendant,
        CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved =
            await ResolveAsync(repositoryId, cancellationToken);

        if (resolved is not Result<(IIssueProvider, MonitoredRepository)>.Success resolvedSuccess)
        {
            Error error = ((Result<(IIssueProvider, MonitoredRepository)>.Failure)resolved).Error;
            return Result<bool>.Fail(error);
        }

        // The provider compare reads any ref as its head, so a commit stands in for the branch name.
        (IIssueProvider provider, MonitoredRepository repo) = resolvedSuccess.Value;
        return await provider.IsAncestorAsync(repo.Slug, ancestor.Value, descendant.Value, cancellationToken);
    }

    private Task<Result<(IIssueProvider Provider, MonitoredRepository Repo)>> ResolveAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken) =>
        RepositoryProviderResolution.ResolveAsync(
            dbContext, credentialResolver, providerFactory, repositoryId, cancellationToken);
}

internal static class PostExitProviderQueriesErrors
{
    public static Error RepositoryNotFound(MonitoredRepositoryId id) =>
        new("PostExitProviderQueries.RepositoryNotFound",
            $"No monitored repository found with id '{id.Value}'.");

    public static Error CredentialNotFound(MonitoredRepositoryId id) =>
        new("PostExitProviderQueries.CredentialNotFound",
            $"No credential covers the repository with id '{id.Value}'.");

    public static Error CredentialTokenNotConfigured(CredentialId id) =>
        new("PostExitProviderQueries.CredentialTokenNotConfigured",
            $"Credential with id '{id.Value}' has no token configured.");

    public static Error CredentialTokenUnreadable(CredentialId id) =>
        new("PostExitProviderQueries.CredentialTokenUnreadable",
            $"Credential with id '{id.Value}' has an unreadable token — the stored ciphertext could not be decrypted.");

    public static Error CredentialTokenInvalid(CredentialId id) =>
        new("PostExitProviderQueries.CredentialTokenInvalid",
            $"Credential with id '{id.Value}' has an invalid token — the provider rejected it.");
}
