using System.Diagnostics;
using System.Text;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.Dispatch;

/// <summary>
/// Gathers the evidence a run's prompt needs from the provider: job logs, test reports, pipelines, issue images, the
/// pull request description and the dependency scan. Reads degrade into the run's input instead of failing it.
/// </summary>
internal sealed class RunEvidenceReader(
    IFailingJobLogQueries failingJobLogQueries,
    IChecksRunQueries checksRunQueries,
    IPipelineResultQueries pipelineResultQueries,
    IIssueImageQueries issueImageQueries,
    IDependencyScanner dependencyScanner,
    IGlobalSettingsQueries settingsQueries,
    IWorkerHostEntryResolver hostEntryResolver,
    IRepositoryDispatchQueries repositoryDispatchQueries,
    IIssueContentQueries issueContentQueries,
    ILogger<RunEvidenceReader> logger)
{
    // Images are downloaded at dispatch and never stored, so every run downloads those of the texts it renders again.
    // A download that fails is named beside its text; it never stops the run.
    internal async Task<IssueImages> ReadIssueImagesAsync(
        MonitoredRepositoryId monitoredRepositoryId,
        int issueNumber,
        DispatchContext? context,
        IReadOnlyList<Clarification> clarifications,
        IssueContent issueContent,
        TrackerContext trackerContext,
        CancellationToken cancellationToken)
    {
        (IReadOnlyList<ReviewComment> trigger, string directory) = context switch
        {
            DispatchContext.Revision { Trigger: RevisionTrigger.ReviewFeedback feedback } =>
                (feedback.Comments, IssueImages.RevisionDirectory),
            DispatchContext.Review => ([], IssueImages.ReviewDirectory),
            _ => ([], IssueImages.RevisionDirectory),
        };

        IReadOnlyList<string> links = IssueImages.LinksIn(
            IssueImageTexts(trigger, issueContent, clarifications, trackerContext));
        if (links.Count == 0)
        {
            return IssueImages.None;
        }

        Result<IReadOnlyList<IssueImageDownload>> result;
        try
        {
            result = await issueImageQueries.DownloadIssueImagesAsync(monitoredRepositoryId, links, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Downloading the issue images for issue #{IssueNumber} threw; the prompt names them as not fetched.",
                issueNumber);
            return IssueImages.Unfetched(links, "the provider could not be reached");
        }

        switch (result)
        {
            case Result<IReadOnlyList<IssueImageDownload>>.Failure failure:
                logger.LogWarning(
                    "Could not download the issue images for issue #{IssueNumber}; the prompt names them as not fetched: {Error}",
                    issueNumber,
                    failure.Error.Message);
                return IssueImages.Unfetched(links, failure.Error.Message);
            case Result<IReadOnlyList<IssueImageDownload>>.Success success:
                return IssueImages.From(success.Value, directory);
            default:
                throw new UnreachableException();
        }
    }

    // The per-run download cap keeps the first uploads in this order, so the texts a run acts on come first: the
    // revision's own review feedback, the issue body, the clarification inputs and the thread newest first, then the
    // Referenced Issue bodies as the prompt renders them, cut at their cap.
    private static IEnumerable<string> IssueImageTexts(
        IReadOnlyList<ReviewComment> trigger,
        IssueContent issueContent,
        IReadOnlyList<Clarification> clarifications,
        TrackerContext trackerContext) =>
        trigger.Select(comment => comment.Body)
            .Append(issueContent.Body)
            .Concat(clarifications.Reverse().SelectMany(ClarificationInputTexts))
            .Concat(issueContent.Comments.Reverse().Select(comment => comment.Body))
            .Concat(trackerContext.ReferencedIssues.Select(
                referenced => SystemPromptBuilder.CapReferencedIssueBody(referenced.Body)));

    private static IEnumerable<string> ClarificationInputTexts(Clarification round) => round switch
    {
        Clarification.Asked { Input: { } input } => input.Parts.OfType<InputPart.Comments>().Select(part => part.Text),
        Clarification.Requested requested => requested.Comments.Select(comment => comment.Body),
        _ => [],
    };

    // Logs are read at dispatch rather than stored with the trigger, so log text never reaches the database. A log
    // that cannot be read leaves its check listed without one: a missing log never blocks a revision. The pipeline's
    // test report replaces a job's log-scanned tests when it names failed tests for that job.
    internal async Task<(IReadOnlyList<FailingJobLog> Logs, CiTestReport TestReport)> ReadFailingJobEvidenceAsync(
        ClaimedIssueDispatch claimed,
        CancellationToken cancellationToken)
    {
        if (claimed.Context is not DispatchContext.Revision { Trigger: RevisionTrigger.FailedChecks failedChecks })
        {
            return ([], new CiTestReport.NotApplicable());
        }

        if (failedChecks.FailingChecks.Any(check => check.Name == ChecksScript.Path))
        {
            return (await ReadChecksRunLogAsync(claimed, failedChecks, cancellationToken), new CiTestReport.NotApplicable());
        }

        IReadOnlyList<FailingJobLog> logs = await ReadFailingJobLogsAsync(claimed, failedChecks, cancellationToken);
        CiTestReport testReport = await ReadFailingTestReportAsync(claimed, failedChecks, cancellationToken);
        return ([.. logs.Select(log => log.WithTestsFrom(testReport))], testReport);
    }

    // A verdict of Foundry's own Checks Run (ADR 0146) has no CI job: its log is the stored tail of the run of the head
    // the verdict was read on. A run that cannot be found leaves the check listed without a log.
    private async Task<IReadOnlyList<FailingJobLog>> ReadChecksRunLogAsync(
        ClaimedIssueDispatch claimed,
        RevisionTrigger.FailedChecks failedChecks,
        CancellationToken cancellationToken)
    {
        if (failedChecks.HeadSha is not { } headSha)
        {
            return [];
        }

        ChecksRunSnapshot? run = await checksRunQueries.FindAsync(claimed.MonitoredRepositoryId, headSha, cancellationToken);
        if (run?.State is not ChecksRunState.Finished finished)
        {
            logger.LogWarning(
                "No finished checks run of {HeadSha} for issue #{IssueNumber}; listing its checks without a log.",
                headSha,
                claimed.IssueNumber);
            return [];
        }

        return [new FailingJobLog(ChecksScript.Path, finished.LogTail, Encoding.UTF8.GetByteCount(finished.LogTail), [], [])];
    }

    // A report that cannot be read is logged and the revision proceeds on the log-scanned tests. A failure to reach
    // the provider at all leaves the provider unknown, so it answers NotApplicable and the prompt says nothing.
    private async Task<CiTestReport> ReadFailingTestReportAsync(
        ClaimedIssueDispatch claimed,
        RevisionTrigger.FailedChecks failedChecks,
        CancellationToken cancellationToken)
    {
        Result<CiTestReport> result;
        try
        {
            result = await failingJobLogQueries.GetFailingTestReportAsync(
                claimed.MonitoredRepositoryId,
                failedChecks.FailingChecks,
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Reading the test report for issue #{IssueNumber} threw; listing the failed tests the job logs name.",
                claimed.IssueNumber);
            return new CiTestReport.NotApplicable();
        }

        switch (result)
        {
            case Result<CiTestReport>.Failure failure:
                logger.LogWarning(
                    "Could not read the test report for issue #{IssueNumber}; listing the failed tests the job logs name: {Error}",
                    claimed.IssueNumber,
                    failure.Error.Message);
                return new CiTestReport.NotApplicable();
            case Result<CiTestReport>.Success { Value: CiTestReport.Unreadable unreadable }:
                logger.LogWarning(
                    "Could not read the test report for issue #{IssueNumber}; listing the failed tests the job logs name: {Reason}",
                    claimed.IssueNumber,
                    unreadable.Reason);
                return unreadable;
            case Result<CiTestReport>.Success success:
                return success.Value;
            default:
                throw new UnreachableException();
        }
    }

    private async Task<IReadOnlyList<FailingJobLog>> ReadFailingJobLogsAsync(
        ClaimedIssueDispatch claimed,
        RevisionTrigger.FailedChecks failedChecks,
        CancellationToken cancellationToken)
    {
        List<FailingJobLog> logs = [];
        foreach (FailingCheck check in failedChecks.FailingChecks)
        {
            Result<CiJobLog> result;
            try
            {
                result = await failingJobLogQueries.GetFailingJobLogAsync(
                    claimed.MonitoredRepositoryId,
                    check,
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    ex,
                    "Reading the log of failing check {CheckName} for issue #{IssueNumber} threw; listing it without a log.",
                    check.Name,
                    claimed.IssueNumber);
                continue;
            }

            if (result is Result<CiJobLog>.Success { Value: CiJobLog.Available available })
            {
                logs.Add(new FailingJobLog(
                    check.Name,
                    available.Text,
                    available.Length,
                    available.FailureExcerpt,
                    available.FailedTests));
            }
            else if (result is Result<CiJobLog>.Failure failure)
            {
                logger.LogWarning(
                    "Could not read the log of failing check {CheckName} for issue #{IssueNumber}; listing it without a log: {Error}",
                    check.Name,
                    claimed.IssueNumber,
                    failure.Error.Message);
            }
        }

        return logs;
    }

    // Only a change to a Dependency Manifest is scanned. A scan that cannot run, or throws, fails its tools rather than
    // the run: the review still starts, and its approval goes to a person.
    internal async Task<DependencyScanFacts> ScanDependenciesAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch claimed,
        PrepareOutcome.Prepared prepared,
        SuppliedReviewFacts reviewFacts,
        RunSourceToken sourceToken,
        CancellationToken cancellationToken)
    {
        if (!DependencyManifestClassifier.ContainsManifest(reviewFacts.ClassifiedPaths))
        {
            return DependencyScanFacts.Unchanged();
        }

        long scanStartedAt = Stopwatch.GetTimestamp();
        try
        {
            DependencyScanRequest request = new(
                startingRun.Id,
                await settingsQueries.GetWorkerImageTagAsync(cancellationToken),
                reviewFacts.ReviewedCommit,
                prepared.Base.DefaultBranchHead,
                await settingsQueries.GetWorkerResourceLimitsAsync(cancellationToken),
                await hostEntryResolver.ResolveAsync(cancellationToken),
                await repositoryDispatchQueries.GetWorkerNuGetConfigAsync(claimed.MonitoredRepositoryId, sourceToken.Value, cancellationToken),
                sourceToken);

            return await dependencyScanner.ScanAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Worker run {WorkerRunId} for issue #{IssueNumber} could not scan its dependencies; the review proceeds with the scan failed.",
                startingRun.Id,
                claimed.IssueNumber);
            return DependencyScanFacts.Failed(ScanFailureReason.ToolError);
        }
        finally
        {
            startingRun.RecordDependencyScanDuration(Stopwatch.GetElapsedTime(scanStartedAt));
        }
    }

    // A revision on failed checks already reads the failing jobs' logs, so only the other revisions read the pipeline
    // again, at the pull request's current head (ADR 0143).
    internal async Task<PipelineInput?> ReadRevisionPipelineAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch? claimed,
        CancellationToken cancellationToken)
    {
        if (claimed?.Context is not DispatchContext.Revision { Trigger: not RevisionTrigger.FailedChecks } revision)
        {
            return null;
        }

        PipelineFacts pipeline = await ReadPipelineAsync(startingRun, claimed, revision.PullRequestUrl, headCommit: null, cancellationToken);
        return PipelineInput.From(pipeline, PipelineInput.RevisionDirectory);
    }

    // A run needs the pipeline only for criteria about it, so a failed read is stated in its input and the run proceeds
    // rather than failing (ADR 0143).
    internal async Task<PipelineFacts> ReadPipelineAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch claimed,
        string pullRequestUrl,
        CommitSha? headCommit,
        CancellationToken cancellationToken)
    {
        Result<PipelineResults> result;
        try
        {
            result = await pipelineResultQueries.GetPipelineResultsAsync(
                claimed.MonitoredRepositoryId,
                pullRequestUrl,
                headCommit?.Value,
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Worker run {WorkerRunId} for issue #{IssueNumber} could not read the CI pipeline; the run proceeds without it.",
                startingRun.Id,
                claimed.IssueNumber);
            return new PipelineFacts.Unreadable("the provider could not be reached");
        }

        if (result is Result<PipelineResults>.Failure failure)
        {
            logger.LogWarning(
                "Worker run {WorkerRunId} for issue #{IssueNumber} could not read the CI pipeline; the run proceeds without it: {Error}",
                startingRun.Id,
                claimed.IssueNumber,
                failure.Error.Message);
            return new PipelineFacts.Unreadable(failure.Error.Message);
        }

        PipelineResults pipeline = ((Result<PipelineResults>.Success)result).Value;

        return CommitSha.TryFrom(pipeline.CommitSha, out CommitSha commit)
            ? new PipelineFacts.Read(
                pipeline.Url,
                commit,
                [.. pipeline.Jobs.Select(job => new PipelineJob(job.Name, job.Status, job.Url, JobLogOf(job.Log)))])
            : new PipelineFacts.Unreadable($"the provider named the pipeline's commit '{pipeline.CommitSha}', which is not a commit SHA");
    }

    private static PipelineJobLog JobLogOf(PipelineJobLogResult log) => log switch
    {
        PipelineJobLogResult.Excerpt excerpt => new PipelineJobLog.Excerpt(excerpt.Text),
        PipelineJobLogResult.OmittedByCap => new PipelineJobLog.OmittedByCap(),
        _ => new PipelineJobLog.Unreadable(),
    };

    // Most reviews need no description, so a failed read leaves the review running with the description marked
    // unreadable rather than failing it.
    internal async Task<LivePullRequestBody> ReadPullRequestDescriptionAsync(
        StartingRun startingRun,
        ClaimedIssueDispatch claimed,
        PullRequestUrl pullRequestUrl,
        CancellationToken cancellationToken)
    {
        Result<string> result;
        try
        {
            result = await issueContentQueries.GetPullRequestDescriptionAsync(
                claimed.MonitoredRepositoryId,
                pullRequestUrl.Value,
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Worker run {WorkerRunId} for issue #{IssueNumber} could not read the pull request description; "
                + "the review proceeds without it.",
                startingRun.Id,
                claimed.IssueNumber);
            return new LivePullRequestBody.Unreadable();
        }

        if (result is Result<string>.Success success)
        {
            return new LivePullRequestBody.Read(success.Value);
        }

        logger.LogWarning(
            "Worker run {WorkerRunId} for issue #{IssueNumber} could not read the pull request description; "
            + "the review proceeds without it: {Error}",
            startingRun.Id,
            claimed.IssueNumber,
            ((Result<string>.Failure)result).Error.Message);

        return new LivePullRequestBody.Unreadable();
    }
}
