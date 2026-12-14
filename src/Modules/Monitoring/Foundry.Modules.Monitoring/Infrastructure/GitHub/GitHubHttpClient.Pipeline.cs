using System.Text.Json;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubHttpClient
{
    private const int WorkflowRunsPerPage = 100;

    /// <summary>
    /// Lists the GitHub Actions jobs that ran on the pull request's head commit, as its pipeline: the workflow runs on
    /// that commit (<c>GET /repos/{owner}/{repo}/actions/runs?head_sha=…</c>, first page) in the order they were created,
    /// each run's latest-attempt jobs in turn. The commit is <paramref name="headCommit"/>, or the pull request's
    /// current head (<c>GET /repos/{owner}/{repo}/pulls/{number}</c>) when <see langword="null"/>. GitHub has no one
    /// page for the runs, so the pipeline's page is the pull request's checks page.
    /// </summary>
    public async Task<Result<ProviderPipeline>> GetPipelineAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string pullRequestUrl,
        string? headCommit,
        string token,
        CancellationToken cancellationToken)
    {
        if (apiBaseUrl.Scheme is not "https")
        {
            return Result<ProviderPipeline>.Fail(GitHubErrors.InvalidBaseUrl);
        }

        if (!TryParsePrNumber(pullRequestUrl, out int prNumber))
        {
            return Result<ProviderPipeline>.Fail(GitHubErrors.InvalidPullRequestUrl);
        }

        string owner = Uri.EscapeDataString(slug.Owner);
        string repo = Uri.EscapeDataString(slug.Name);
        string? sha = headCommit;

        if (sha is null)
        {
            Result<GitHubPullRequestHeadShaDto> pullRequest = await GetRestJsonAsync<GitHubPullRequestHeadShaDto>(
                new Uri(EnsureTrailingSlash(apiBaseUrl), $"repos/{owner}/{repo}/pulls/{prNumber}"),
                token,
                cancellationToken);

            if (pullRequest is not Result<GitHubPullRequestHeadShaDto>.Success { Value.Head.Sha: { Length: > 0 } currentHead })
            {
                return pullRequest is Result<GitHubPullRequestHeadShaDto>.Failure failure
                    ? Result<ProviderPipeline>.Fail(failure.Error)
                    : Result<ProviderPipeline>.Fail(PipelineErrors.NoPipeline());
            }

            sha = currentHead;
        }

        Result<GitHubWorkflowRunsDto> runs = await GetRestJsonAsync<GitHubWorkflowRunsDto>(
            new Uri(
                EnsureTrailingSlash(apiBaseUrl),
                $"repos/{owner}/{repo}/actions/runs?head_sha={Uri.EscapeDataString(sha)}&per_page={WorkflowRunsPerPage}"),
            token,
            cancellationToken);

        if (runs is not Result<GitHubWorkflowRunsDto>.Success { Value: { } runsDto })
        {
            return Result<ProviderPipeline>.Fail(((Result<GitHubWorkflowRunsDto>.Failure)runs).Error);
        }

        if (runsDto.WorkflowRuns is not { Count: > 0 } workflowRuns)
        {
            return Result<ProviderPipeline>.Fail(PipelineErrors.NoPipeline());
        }

        List<ProviderPipelineJob> jobs = [];

        foreach (GitHubWorkflowRunDto run in workflowRuns.OrderBy(run => run.Id))
        {
            Result<IReadOnlyList<WorkflowRunJob>> listed =
                await ListWorkflowRunJobsAsync(apiBaseUrl, slug, run.Id, token, cancellationToken);

            if (listed is not Result<IReadOnlyList<WorkflowRunJob>>.Success { Value: { } runJobs })
            {
                return Result<ProviderPipeline>.Fail(((Result<IReadOnlyList<WorkflowRunJob>>.Failure)listed).Error);
            }

            jobs.AddRange(runJobs.Select(job => new ProviderPipelineJob(
                job.Id,
                job.Name,
                job.Conclusion ?? job.Status ?? string.Empty,
                job.HtmlUrl,
                Checks.IsGitHubCheckRunFailure(job.Conclusion))));
        }

        return Result<ProviderPipeline>.Ok(new ProviderPipeline($"{pullRequestUrl.TrimEnd('/')}/checks", sha, jobs));
    }

    private async Task<Result<T>> GetRestJsonAsync<T>(Uri requestUri, string token, CancellationToken cancellationToken)
        where T : class
    {
        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        AddGitHubHeaders(request, token);

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return Result<T>.Fail(ErrorFromNonSuccess(response));
        }

        RecordRestHeadroom(response);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        try
        {
            return JsonSerializer.Deserialize<T>(body, JsonOptions) is { } value
                ? Result<T>.Ok(value)
                : Result<T>.Fail(new Error("GitHub.ProviderError", $"GitHub answered {requestUri.AbsolutePath} with an empty body."));
        }
        catch (JsonException ex)
        {
            return Result<T>.Fail(new Error(
                "GitHub.ProviderError",
                $"GitHub answered {requestUri.AbsolutePath} with a body that could not be read: {ex.GetType().Name}."));
        }
    }

    private sealed record GitHubPullRequestHeadShaDto(GitHubPullRequestHeadShaRefDto? Head);

    private sealed record GitHubPullRequestHeadShaRefDto(string? Sha);

    private sealed record GitHubWorkflowRunsDto(IReadOnlyList<GitHubWorkflowRunDto>? WorkflowRuns);

    private sealed record GitHubWorkflowRunDto(long Id);
}
