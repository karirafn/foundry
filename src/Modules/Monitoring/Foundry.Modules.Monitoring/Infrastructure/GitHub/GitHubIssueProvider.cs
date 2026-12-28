using System.Diagnostics;
using System.Text.RegularExpressions;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using ProviderChecks = Foundry.Modules.Monitoring.Features.Providers.Checks.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.IssueFiling;
using Foundry.Modules.Monitoring.Features.Providers.Merge;
using Foundry.Modules.Monitoring.Features.Providers.Publishing;
using Foundry.Modules.Monitoring.Features.Providers.RootDirectory;
using Foundry.Modules.Monitoring.Features.Providers.TrackerReads;
using Foundry.Modules.Monitoring.Features.Webhooks;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

internal sealed partial class GitHubIssueProvider(
    GitHubHttpClient httpClient,
    GitHubJobLogClient jobLogClient,
    ActionableFeedbackPolicy feedbackPolicy,
    WriteAccessCommentFilter writeAccessFilter,
    IssueTextAcceptance textAcceptance,
    string token,
    Uri apiBaseUrl) : IIssueProvider
{
    // Per-poll cache: populated by GetIssuesAsync; null until the first call.
    // Lives on the instance because GitHubIssueProvider is newed per poll cycle.
    private Dictionary<int, IReadOnlyList<int>>? _blockedByByIssueNumber;

    public async Task<Result<IssueListing>> GetIssuesAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        Result<IssueListingWithDependencies> result = await httpClient.GetIssuesWithDependenciesAsync(
            apiBaseUrl, slug, token, cancellationToken);

        if (result is not Result<IssueListingWithDependencies>.Success success)
        {
            Error error = ((Result<IssueListingWithDependencies>.Failure)result).Error;
            return Result<IssueListing>.Fail(error);
        }

        _blockedByByIssueNumber = new Dictionary<int, IReadOnlyList<int>>(success.Value.BlockedBy);
        return Result<IssueListing>.Ok(success.Value.Listing);
    }

    public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        if (_blockedByByIssueNumber is null)
        {
            // No issue fetch this instance — fall back to REST for defensive correctness.
            return httpClient.GetDependenciesAsync(apiBaseUrl, slug, issueNumber, token, cancellationToken);
        }

        if (_blockedByByIssueNumber.TryGetValue(issueNumber, out IReadOnlyList<int>? blockers))
        {
            return Task.FromResult(Result<IReadOnlyList<int>>.Ok(blockers));
        }

        // Issue was fetched but had no same-repo non-closed blockers.
        return Task.FromResult(Result<IReadOnlyList<int>>.Ok((IReadOnlyList<int>)[]));
    }

    public Task<Result<IReadOnlyList<IssueReference>>> GetIssueLinksAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        return httpClient.GetIssueLinksAsync(apiBaseUrl, slug, issueNumber, token, cancellationToken);
    }

    public Task<Result<ProviderReferencedIssue>> GetReferencedIssueAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        return httpClient.GetReferencedIssueAsync(apiBaseUrl, slug, issueNumber, token, cancellationToken);
    }

    public Task<Result<IReadOnlyList<OpenIssue>>> GetOpenIssuesAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        return httpClient.GetOpenIssuesAsync(apiBaseUrl, slug, token, cancellationToken);
    }

    public Task<Result<bool>> IsIssueClosedAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        return httpClient.IsIssueClosedAsync(apiBaseUrl, slug, issueNumber, token, cancellationToken);
    }

    public Task<Result<IssueStatus>> GetIssueStatusAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        return httpClient.GetIssueStatusAsync(apiBaseUrl, slug, issueNumber, token, cancellationToken);
    }

    public Task<Result<BranchHead>> GetBranchHeadAsync(
        RepositorySlug slug,
        string branchName,
        CancellationToken cancellationToken)
    {
        return httpClient.GetBranchHeadAsync(apiBaseUrl, slug, branchName, token, cancellationToken);
    }

    public async Task<Result<BranchHead>> GetDefaultBranchHeadAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        Result<string> defaultBranchResult = await GetDefaultBranchAsync(slug, cancellationToken);

        return defaultBranchResult switch
        {
            Result<string>.Success defaultBranch =>
                await httpClient.GetBranchHeadAsync(apiBaseUrl, slug, defaultBranch.Value, token, cancellationToken),
            Result<string>.Failure failure => Result<BranchHead>.Fail(failure.Error),
            _ => throw new UnreachableException(),
        };
    }

    public Task<Result<PullRequestState>> GetPullRequestStateAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        return httpClient.GetPullRequestStateAsync(apiBaseUrl, slug, pullRequestUrl, token, cancellationToken);
    }

    public Task<Result<string>> GetPullRequestBodyAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        return httpClient.GetPullRequestBodyAsync(apiBaseUrl, slug, pullRequestUrl, token, cancellationToken);
    }

    public Task<Result<MergeCommitLookup>> GetMergeCommitAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        return httpClient.GetMergeCommitAsync(apiBaseUrl, slug, pullRequestUrl, token, cancellationToken);
    }

    public async Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        DateTimeOffset since,
        PostedCommentIds postedComments,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ProviderComment>> rawResult = await httpClient.GetPullRequestReviewFeedbackAsync(
            apiBaseUrl, slug, pullRequestUrl, token, cancellationToken);

        if (rawResult is not Result<IReadOnlyList<ProviderComment>>.Success rawSuccess)
        {
            Error error = ((Result<IReadOnlyList<ProviderComment>>.Failure)rawResult).Error;
            return Result<ReviewFeedback>.Fail(error);
        }

        IReadOnlyList<ProviderComment> candidates = ActionableFeedbackPolicy.SelectCandidates(rawSuccess.Value, since, postedComments);
        Result<IReadOnlyList<ProviderComment>> filtered = await writeAccessFilter.ApplyAsync(
            candidates, WriteAccessReader(slug), _ => true, $"pull request {pullRequestUrl}", cancellationToken);

        return filtered is Result<IReadOnlyList<ProviderComment>>.Success kept
            ? Result<ReviewFeedback>.Ok(feedbackPolicy.Summarize(kept.Value))
            : Result<ReviewFeedback>.Fail(((Result<IReadOnlyList<ProviderComment>>.Failure)filtered).Error);
    }

    public async Task<Result<IReadOnlyList<ProviderComment>>> GetIssueFeedbackAsync(
        RepositorySlug slug,
        int issueNumber,
        DateTimeOffset since,
        PostedCommentIds postedComments,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ProviderComment>> rawResult = await httpClient.GetIssueCommentsAsync(
            apiBaseUrl, slug, issueNumber, since, token, cancellationToken);

        if (rawResult is not Result<IReadOnlyList<ProviderComment>>.Success rawSuccess)
        {
            return rawResult;
        }

        // System notes and bots stay in for the caller to judge, so the rule decides only the rest.
        return await writeAccessFilter.ApplyAsync(
            IssueFeedbackSelection.Apply(rawSuccess.Value, since, postedComments),
            WriteAccessReader(slug),
            comment => !comment.IsSystem && !comment.AuthorIsBot,
            $"issue #{issueNumber}",
            cancellationToken);
    }

    public Task<Result<bool>> IsIssueTextAcceptedAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken) =>
        textAcceptance.IsAcceptedAsync(
            WriteAccessReader(slug),
            () => httpClient.GetIssueTextHistoryAsync(apiBaseUrl, slug, issueNumber, token, cancellationToken),
            cancellationToken);

    public async Task<Result<ProviderIssueContent>> GetIssueContentAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        Result<ProviderIssueText> textResult = await httpClient.GetIssueTextAsync(
            apiBaseUrl, slug, issueNumber, token, cancellationToken);

        if (textResult is not Result<ProviderIssueText>.Success text)
        {
            return Result<ProviderIssueContent>.Fail(((Result<ProviderIssueText>.Failure)textResult).Error);
        }

        Result<bool> acceptedResult = await IsIssueTextAcceptedAsync(slug, issueNumber, cancellationToken);

        if (acceptedResult is not Result<bool>.Success accepted)
        {
            return Result<ProviderIssueContent>.Fail(((Result<bool>.Failure)acceptedResult).Error);
        }

        if (!accepted.Value)
        {
            return Result<ProviderIssueContent>.Fail(IssueContentErrors.TextNotAccepted());
        }

        Result<IReadOnlyList<ProviderComment>> commentsResult = await httpClient.GetIssueCommentsAsync(
            apiBaseUrl, slug, issueNumber, DateTimeOffset.UnixEpoch, token, cancellationToken);

        if (commentsResult is not Result<IReadOnlyList<ProviderComment>>.Success comments)
        {
            return Result<ProviderIssueContent>.Fail(((Result<IReadOnlyList<ProviderComment>>.Failure)commentsResult).Error);
        }

        // A GitHub App's comments stay in issue content, because an owner installed the app.
        Result<IReadOnlyList<ProviderComment>> filtered = await writeAccessFilter.ApplyAsync(
            comments.Value,
            WriteAccessReader(slug),
            comment => !comment.AuthorIsBot,
            $"issue #{issueNumber}",
            cancellationToken);

        if (filtered is not Result<IReadOnlyList<ProviderComment>>.Success kept)
        {
            return Result<ProviderIssueContent>.Fail(((Result<IReadOnlyList<ProviderComment>>.Failure)filtered).Error);
        }

        return Result<ProviderIssueContent>.Ok(new ProviderIssueContent(
            text.Value.Title,
            text.Value.Body,
            [.. kept.Value
                .OrderBy(comment => comment.CreatedAt)]));
    }

    public Task<Result<ProviderCommentId>> PostCommentAsync(
        RepositorySlug slug,
        CommentThread thread,
        string body,
        CancellationToken cancellationToken)
    {
        return httpClient.PostIssueCommentAsync(apiBaseUrl, slug, thread, body, token, cancellationToken);
    }

    public Task<Result<InlineReviewPosting>> PostInlineReviewAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        string commitSha,
        string summary,
        IReadOnlyList<InlineComment> comments,
        CancellationToken cancellationToken) =>
        httpClient.PostPullRequestReviewAsync(
            apiBaseUrl, slug, pullRequestUrl, commitSha, summary, comments, token, cancellationToken);

    public Task<Result> AddBlockerAsync(
        RepositorySlug slug,
        int issueNumber,
        int blockerNumber,
        CancellationToken cancellationToken)
    {
        return httpClient.AddBlockerAsync(apiBaseUrl, slug, issueNumber, blockerNumber, token, cancellationToken);
    }

    public Task<Result<IReadOnlyList<string>>> ListLabelsAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken) =>
        httpClient.ListLabelsAsync(apiBaseUrl, slug, token, cancellationToken);

    public Task<Result<FiledIssue>> CreateIssueAsync(
        RepositorySlug slug,
        string title,
        string body,
        IReadOnlyList<string> labels,
        CancellationToken cancellationToken) =>
        httpClient.CreateIssueAsync(apiBaseUrl, slug, title, body, labels, token, cancellationToken);

    public Task<Result<MarkerSearch>> FindIssueByMarkerAsync(
        RepositorySlug slug,
        string marker,
        CancellationToken cancellationToken) =>
        httpClient.FindIssueByMarkerAsync(apiBaseUrl, slug, marker, token, cancellationToken);

    public async Task<Result<string>> CreatePullRequestAsync(
        RepositorySlug slug,
        string sourceBranch,
        string title,
        string body,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return Result<string>.Fail(RunPublishingErrors.Permanent("A pull request title must not be empty."));
        }

        Result<string> defaultBranchResult = await GetDefaultBranchAsync(slug, cancellationToken);

        if (defaultBranchResult is not Result<string>.Success defaultBranchSuccess)
        {
            return defaultBranchResult;
        }

        Result<PullRequestCreation> creation = await httpClient.CreatePullRequestAsync(
            apiBaseUrl, slug, defaultBranchSuccess.Value, sourceBranch, title, body, token, cancellationToken);

        return creation switch
        {
            Result<PullRequestCreation>.Success { Value: PullRequestCreation.Opened opened } =>
                Result<string>.Ok(opened.WebUrl),
            Result<PullRequestCreation>.Success { Value: PullRequestCreation.AlreadyOpen } =>
                await FindOpenPullRequestAsync(slug, sourceBranch, cancellationToken),
            Result<PullRequestCreation>.Failure failure => Result<string>.Fail(failure.Error),
            _ => throw new UnreachableException(),
        };
    }

    public Task<Result> UpdatePullRequestBodyAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        string body,
        CancellationToken cancellationToken)
    {
        return httpClient.UpdatePullRequestBodyAsync(apiBaseUrl, slug, pullRequestUrl, body, token, cancellationToken);
    }

    public Task<Result> MarkPullRequestReadyAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        return httpClient.MarkPullRequestReadyAsync(apiBaseUrl, slug, pullRequestUrl, token, cancellationToken);
    }

    public Task<Result<CommitIdentity>> GetAuthenticatedIdentityAsync(CancellationToken cancellationToken)
    {
        return httpClient.GetAuthenticatedIdentityAsync(apiBaseUrl, token, cancellationToken);
    }

    public Task<Result<bool>> IsAncestorAsync(
        RepositorySlug slug,
        string ancestorRef,
        string branchName,
        CancellationToken cancellationToken)
    {
        return httpClient.IsAncestorAsync(apiBaseUrl, slug, ancestorRef, branchName, token, cancellationToken);
    }

    public Task<Result<RootDirectoryListing>> ListRootDirectoryAsync(
        RepositorySlug slug,
        string? ifNoneMatch,
        CancellationToken cancellationToken)
    {
        return httpClient.ListRootDirectoryAsync(apiBaseUrl, slug, ifNoneMatch, token, cancellationToken);
    }

    public Task<Result<string>> ReadBlobAsync(
        RepositorySlug slug,
        string blobSha,
        CancellationToken cancellationToken)
    {
        return httpClient.ReadBlobAsync(apiBaseUrl, slug, blobSha, token, cancellationToken);
    }

    public async Task<Result<BranchProtection>> GetBranchProtectionAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        Result<string> defaultBranchResult = await GetDefaultBranchAsync(slug, cancellationToken);

        if (defaultBranchResult is not Result<string>.Success defaultBranchSuccess)
        {
            Error error = ((Result<string>.Failure)defaultBranchResult).Error;
            return Result<BranchProtection>.Fail(error);
        }

        string defaultBranch = defaultBranchSuccess.Value;

        Result<BranchRules> rulesResult = await httpClient.GetBranchRulesAsync(
            apiBaseUrl,
            slug,
            defaultBranch,
            token,
            cancellationToken);

        if (rulesResult is not Result<BranchRules>.Success rulesSuccess)
        {
            Error error = ((Result<BranchRules>.Failure)rulesResult).Error;
            return Result<BranchProtection>.Fail(error);
        }

        BranchRules rules = rulesSuccess.Value;
        if (rules.IsUnavailableOnPlan)
        {
            return Result<BranchProtection>.Ok(BranchProtection.UnavailableOnPlan(defaultBranch));
        }

        return Result<BranchProtection>.Ok(new BranchProtection(
            defaultBranch,
            rules.RejectDirectPushes,
            rules.RejectForcePushes,
            rules.RejectDeletion));
    }

    public Task<Result> ApplyBranchRulesAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        return httpClient.ApplyBranchRulesAsync(apiBaseUrl, slug, token, cancellationToken);
    }

    public Task<Result<WebhookUpsert>> UpsertWebhookAsync(
        RepositorySlug slug,
        WebhookHookSpec spec,
        CancellationToken cancellationToken)
    {
        return httpClient.UpsertWebhookAsync(apiBaseUrl, slug, spec, token, cancellationToken);
    }

    public Task<Result> TestWebhookAsync(
        RepositorySlug slug,
        long providerHookId,
        CancellationToken cancellationToken)
    {
        return httpClient.TestWebhookAsync(apiBaseUrl, slug, providerHookId, token, cancellationToken);
    }

    public Task<Result<int>> DeleteWebhooksAsync(
        RepositorySlug slug,
        string hookId,
        CancellationToken cancellationToken)
    {
        return httpClient.DeleteWebhooksAsync(
            apiBaseUrl,
            slug,
            WebhookHookPath.For(WebhookProvider.GitHub, hookId),
            token,
            cancellationToken);
    }

    public async Task<Result<bool>> CreateBranchAsync(
        RepositorySlug slug,
        string branchName,
        CancellationToken cancellationToken)
    {
        Result<string> defaultBranchResult = await GetDefaultBranchAsync(slug, cancellationToken);

        if (defaultBranchResult is not Result<string>.Success defaultBranchSuccess)
        {
            Error error = ((Result<string>.Failure)defaultBranchResult).Error;
            return Result<bool>.Fail(error);
        }

        return await httpClient.CreateBranchAsync(
            apiBaseUrl,
            slug,
            defaultBranchSuccess.Value,
            branchName,
            token,
            cancellationToken);
    }

    public async Task<Result<bool>> DeleteBranchAsync(
        RepositorySlug slug,
        string branchName,
        CancellationToken cancellationToken)
    {
        Result<string> defaultBranchResult = await GetDefaultBranchAsync(slug, cancellationToken);

        if (defaultBranchResult is not Result<string>.Success defaultBranchSuccess)
        {
            Error error = ((Result<string>.Failure)defaultBranchResult).Error;
            return Result<bool>.Fail(error);
        }

        if (string.Equals(defaultBranchSuccess.Value, branchName, StringComparison.Ordinal))
        {
            return Result<bool>.Fail(BranchDeletionErrors.DefaultBranch(branchName));
        }

        return await httpClient.DeleteBranchAsync(apiBaseUrl, slug, branchName, token, cancellationToken);
    }

    public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
        RepositorySlug slug,
        string branchName,
        CommitSha? publishedHead,
        CancellationToken cancellationToken)
    {
        return httpClient.GetMergeRequestByBranchAsync(apiBaseUrl, slug, branchName, token, publishedHead, cancellationToken);
    }

    public async Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
        RepositorySlug slug,
        string branchName,
        CancellationToken cancellationToken)
    {
        Result<string> defaultBranchResult = await GetDefaultBranchAsync(slug, cancellationToken);

        if (defaultBranchResult is not Result<string>.Success defaultBranchSuccess)
        {
            Error error = ((Result<string>.Failure)defaultBranchResult).Error;
            return Result<BranchCommitSummary>.Fail(error);
        }

        return await httpClient.GetBranchCommitSummaryAsync(
            apiBaseUrl,
            slug,
            defaultBranchSuccess.Value,
            branchName,
            token,
            cancellationToken);
    }

    public Task<Result<bool>> CanPushAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        return httpClient.GetPushPermissionAsync(apiBaseUrl, slug, token, cancellationToken);
    }

    public Task<Result<ProviderChecks>> GetChecksAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        return httpClient.GetChecksAsync(apiBaseUrl, slug, pullRequestUrl, token, cancellationToken);
    }

    // Check-to-job mapping. GitHub's docs do not state that a check run ID equals an Actions job ID, so the ID is
    // never taken from the check itself. A check created by GitHub Actions links (details_url) to its job page,
    // https://{host}/{owner}/{repo}/actions/runs/{run_id}/job/{job_id}. The run ID from that link selects the run;
    // "List jobs for a workflow run" (GET /repos/{owner}/{repo}/actions/runs/{run_id}/jobs) then names the job whose
    // html_url is that same page — its `id` is the job ID "Download job logs for a workflow run"
    // (GET /repos/{owner}/{repo}/actions/jobs/{job_id}/logs) takes. When no html_url matches, a single job with
    // the check's name is used: an Actions check run carries its job's name. Any other check — a commit status, a
    // third-party check app, a run in another repository — is not a job whose log Foundry can read.
    public async Task<Result<CiJobLookup>> ResolveCiJobAsync(
        RepositorySlug slug,
        FailingCheck check,
        CancellationToken cancellationToken)
    {
        if (!TryParseActionsRunId(slug, check.DetailsUrl, out long runId))
        {
            return Result<CiJobLookup>.Ok(new CiJobLookup.NotACiJob());
        }

        Result<IReadOnlyList<WorkflowRunJob>> jobsResult =
            await httpClient.ListWorkflowRunJobsAsync(apiBaseUrl, slug, runId, token, cancellationToken);

        if (jobsResult is not Result<IReadOnlyList<WorkflowRunJob>>.Success jobsSuccess)
        {
            return Result<CiJobLookup>.Fail(((Result<IReadOnlyList<WorkflowRunJob>>.Failure)jobsResult).Error);
        }

        IReadOnlyList<WorkflowRunJob> jobs = jobsSuccess.Value;
        WorkflowRunJob? job = jobs.FirstOrDefault(candidate => IsSamePage(candidate.HtmlUrl, check.DetailsUrl));

        if (job is null)
        {
            List<WorkflowRunJob> sameName = jobs
                .Where(candidate => string.Equals(candidate.Name, check.Name, StringComparison.Ordinal))
                .ToList();
            job = sameName.Count == 1 ? sameName[0] : null;
        }

        return job is null
            ? Result<CiJobLookup>.Ok(new CiJobLookup.NotACiJob())
            : Result<CiJobLookup>.Ok(new CiJobLookup.Found(job.Id));
    }

    public Task<Result> RetryCiJobAsync(
        RepositorySlug slug,
        long jobId,
        CancellationToken cancellationToken)
    {
        return httpClient.RerunJobAsync(apiBaseUrl, slug, jobId, token, cancellationToken);
    }

    public Task<Result<ProviderPipeline>> GetPipelineAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        string? headCommit,
        CancellationToken cancellationToken)
    {
        return httpClient.GetPipelineAsync(apiBaseUrl, slug, pullRequestUrl, headCommit, token, cancellationToken);
    }

    public Task<Result<CiJobLog.Available>> GetJobLogAsync(
        RepositorySlug slug,
        long jobId,
        CancellationToken cancellationToken)
    {
        return jobLogClient.GetJobLogAsync(apiBaseUrl, slug, jobId, token, cancellationToken);
    }

    public Task<Result<ChangedPaths>> GetChangedPathsAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        return httpClient.GetChangedPathsAsync(apiBaseUrl, slug, pullRequestUrl, token, cancellationToken);
    }

    public Task<Result<MergeRequestOutcome>> MergePullRequestAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        string expectedHeadSha,
        CancellationToken cancellationToken)
    {
        return httpClient.MergePullRequestAsync(apiBaseUrl, slug, pullRequestUrl, expectedHeadSha, token, cancellationToken);
    }

    private async Task<Result<string>> FindOpenPullRequestAsync(
        RepositorySlug slug,
        string sourceBranch,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<string>> open = await httpClient.ListOpenPullRequestUrlsAsync(
            apiBaseUrl, slug, sourceBranch, token, cancellationToken);

        return open switch
        {
            Result<IReadOnlyList<string>>.Success { Value: [string url, ..] } => Result<string>.Ok(url),
            Result<IReadOnlyList<string>>.Success => Result<string>.Fail(RunPublishingErrors.Permanent(
                $"GitHub reports a pull request already exists for '{sourceBranch}' on {slug}, but none is open.")),
            Result<IReadOnlyList<string>>.Failure failure => Result<string>.Fail(failure.Error),
            _ => throw new UnreachableException(),
        };
    }

    private Task<Result<string>> GetDefaultBranchAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        return httpClient.GetDefaultBranchAsync(apiBaseUrl, slug, token, cancellationToken);
    }

    private static bool TryParseActionsRunId(RepositorySlug slug, string? detailsUrl, out long runId)
    {
        runId = 0;
        if (!Uri.TryCreate(detailsUrl, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        Match match = ActionsJobPagePattern().Match(uri.AbsolutePath);
        return match.Success
            && string.Equals(Uri.UnescapeDataString(match.Groups["owner"].Value), slug.Owner, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Uri.UnescapeDataString(match.Groups["repo"].Value), slug.Name, StringComparison.OrdinalIgnoreCase)
            && long.TryParse(match.Groups["run"].Value, out runId);
    }

    // Compares host and path only: a details URL may carry a query (e.g. ?pr=12) the job's html_url lacks.
    private static bool IsSamePage(string? jobHtmlUrl, string? detailsUrl) =>
        Uri.TryCreate(jobHtmlUrl, UriKind.Absolute, out Uri? jobPage)
        && Uri.TryCreate(detailsUrl, UriKind.Absolute, out Uri? checkPage)
        && string.Equals(jobPage.Host, checkPage.Host, StringComparison.OrdinalIgnoreCase)
        && string.Equals(
            jobPage.AbsolutePath.TrimEnd('/'),
            checkPage.AbsolutePath.TrimEnd('/'),
            StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^/(?<owner>[^/]+)/(?<repo>[^/]+)/actions/runs/(?<run>\d+)/job/\d+/?$")]
    private static partial Regex ActionsJobPagePattern();

    private GitHubWriteAccessReader WriteAccessReader(RepositorySlug slug) => new(httpClient, token, apiBaseUrl, slug);
}
