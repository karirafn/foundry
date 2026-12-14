namespace Foundry.Modules.Monitoring.Infrastructure.GitHub;

/// <summary>A job of a GitHub Actions workflow run, as listed by the run's jobs endpoint.</summary>
/// <remarks><paramref name="Status"/> is queued, in_progress or completed; a completed job also has its <paramref name="Conclusion"/>.</remarks>
internal sealed record WorkflowRunJob(long Id, string Name, string? HtmlUrl, string? Status = null, string? Conclusion = null);
