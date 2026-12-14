using System.Text.Json;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Infrastructure.GitLab;

internal sealed partial class GitLabHttpClient
{
    private const int PipelineJobsPerPage = 100;

    /// <summary>
    /// Lists the merge request's head pipeline and its jobs (<c>GET /projects/:id/merge_requests/:iid</c>, then
    /// <c>GET /projects/:id/pipelines/:pipeline_id/jobs</c>, one page of <see cref="PipelineJobsPerPage"/>), in pipeline
    /// order: ascending job id, the order GitLab created them in. A head pipeline on another commit than
    /// <paramref name="headCommit"/> is not that commit's pipeline, so it fails.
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
            return Result<ProviderPipeline>.Fail(GitLabErrors.InvalidBaseUrl);
        }

        if (!TryParseMrIid(pullRequestUrl, out int mrIid))
        {
            return Result<ProviderPipeline>.Fail(GitLabErrors.InvalidMergeRequestUrl);
        }

        string encodedPath = Uri.EscapeDataString(slug.FullPath);
        Result<GitLabMergeRequestHeadPipelineDto> mergeRequest = await GetJsonAsync<GitLabMergeRequestHeadPipelineDto>(
            new Uri(EnsureTrailingSlash(apiBaseUrl), $"projects/{encodedPath}/merge_requests/{mrIid}"),
            token,
            cancellationToken);

        if (mergeRequest is not Result<GitLabMergeRequestHeadPipelineDto>.Success { Value: { } dto })
        {
            return Result<ProviderPipeline>.Fail(((Result<GitLabMergeRequestHeadPipelineDto>.Failure)mergeRequest).Error);
        }

        if (dto.HeadPipeline is not { Id: long pipelineId, Sha: { Length: > 0 } pipelineSha, WebUrl: { Length: > 0 } pipelineUrl })
        {
            return Result<ProviderPipeline>.Fail(PipelineErrors.NoPipeline());
        }

        if (headCommit is not null && !string.Equals(pipelineSha, headCommit, StringComparison.OrdinalIgnoreCase))
        {
            return Result<ProviderPipeline>.Fail(PipelineErrors.OtherCommit(pipelineSha, headCommit));
        }

        Result<List<GitLabPipelineJobDto>> listed = await GetJsonAsync<List<GitLabPipelineJobDto>>(
            new Uri(
                EnsureTrailingSlash(apiBaseUrl),
                $"projects/{encodedPath}/pipelines/{pipelineId}/jobs?per_page={PipelineJobsPerPage}"),
            token,
            cancellationToken);

        if (listed is not Result<List<GitLabPipelineJobDto>>.Success { Value: { } jobs })
        {
            return Result<ProviderPipeline>.Fail(((Result<List<GitLabPipelineJobDto>>.Failure)listed).Error);
        }

        if (jobs.Count == PipelineJobsPerPage)
        {
            logger.LogWarning(
                "GitLab returned a full jobs page ({PageSize} jobs) for pipeline {PipelineId} in {Repository}; further jobs were not read.",
                PipelineJobsPerPage,
                pipelineId,
                slug.FullPath);
        }

        return Result<ProviderPipeline>.Ok(new ProviderPipeline(
            pipelineUrl,
            pipelineSha,
            [.. jobs
                .Where(job => job is not null)
                .OrderBy(job => job.Id)
                .Select(job => new ProviderPipelineJob(
                    job.Id,
                    job.Name ?? string.Empty,
                    job.Status ?? string.Empty,
                    job.WebUrl,
                    string.Equals(job.Status, FailedPipelineStatus, StringComparison.Ordinal)))]));
    }

    private async Task<Result<T>> GetJsonAsync<T>(Uri requestUri, string token, CancellationToken cancellationToken)
        where T : class
    {
        using HttpRequestMessage request = new(HttpMethod.Get, requestUri);
        AddCommonHeaders(request, token);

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
                : Result<T>.Fail(GitLabErrors.ProviderError($"GitLab answered {requestUri.AbsolutePath} with an empty body."));
        }
        catch (JsonException ex)
        {
            return Result<T>.Fail(GitLabErrors.ProviderError(
                $"GitLab answered {requestUri.AbsolutePath} with a body that could not be read: {ex.GetType().Name}."));
        }
    }

    private sealed record GitLabMergeRequestHeadPipelineDto(GitLabHeadPipelineDto? HeadPipeline);

    private sealed record GitLabHeadPipelineDto(long? Id, string? Sha, string? WebUrl);

    private sealed record GitLabPipelineJobDto(long Id, string? Name, string? Status, string? WebUrl);
}
