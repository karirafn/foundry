using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Settings.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts.Queries;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Settings.Features;

internal sealed class GlobalSettingsQueries(
    DbContext dbContext,
    IWebhookIngressProbe ingressProbe,
    IDispatchPauseQueries dispatchPauseQueries,
    MonitoredRepositoryCheck monitoredRepositoryCheck) : IGlobalSettingsQueries
{
    public async Task<GlobalSettingsSummary?> GetSettingsAsync(CancellationToken cancellationToken)
    {
        GlobalSettings? settings = await dbContext.FindGlobalSettingsNoTrackingAsync(cancellationToken);

        return settings is null
            ? null
            : await GlobalSettingsMapper.ToSummaryAsync(settings, dispatchPauseQueries, ingressProbe.Port, cancellationToken);
    }

    public async Task<int> GetMaxConcurrentAsync(CancellationToken cancellationToken)
    {
        int? value = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => (int?)s.MaxConcurrent)
            .FirstOrDefaultAsync(cancellationToken);

        return value ?? GlobalSettings.DefaultMaxConcurrent;
    }

    public async Task<int> GetTimeoutMinutesAsync(CancellationToken cancellationToken)
    {
        int? value = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => (int?)s.TimeoutMinutes)
            .FirstOrDefaultAsync(cancellationToken);

        return value ?? GlobalSettings.DefaultTimeoutMinutes;
    }

    public async Task<int> GetProbeIntervalMinutesAsync(CancellationToken cancellationToken)
    {
        int? value = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => (int?)s.ProbeIntervalMinutes)
            .FirstOrDefaultAsync(cancellationToken);

        return value ?? GlobalSettings.DefaultProbeIntervalMinutes;
    }

    public async Task<int> GetPollIntervalSecondsAsync(CancellationToken cancellationToken)
    {
        int? value = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => (int?)s.PollIntervalSeconds)
            .FirstOrDefaultAsync(cancellationToken);

        return value ?? GlobalSettings.DefaultPollIntervalSeconds;
    }

    public async Task<TimeSpan> GetAwaitingInputReminderDelayAsync(CancellationToken cancellationToken)
    {
        int? hours = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => (int?)s.AwaitingInputReminderDelayHours)
            .FirstOrDefaultAsync(cancellationToken);

        return TimeSpan.FromHours(hours ?? GlobalSettings.DefaultAwaitingInputReminderDelayHours);
    }

    public async Task<bool> GetAutoResumeOnUsageResetAsync(CancellationToken cancellationToken)
    {
        bool? value = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => (bool?)s.AutoResumeOnUsageReset)
            .FirstOrDefaultAsync(cancellationToken);

        return value ?? true;
    }

    public async Task<ImageBuildStatus> GetImageBuildStatusAsync(CancellationToken cancellationToken)
    {
        GlobalSettings? settings = await dbContext.FindGlobalSettingsNoTrackingAsync(cancellationToken);

        if (settings is null)
        {
            return ImageBuildStatus.Idle;
        }

        return settings.ImageBuildState.ToStatus();
    }

    public async Task<string> GetWorkerImageTagAsync(CancellationToken cancellationToken)
    {
        // WorkerImageConfiguration is stored as a JSON blob and cannot be projected
        // into a SQL column — the full entity must be loaded and the value read in memory.
        GlobalSettings? settings = await dbContext.FindGlobalSettingsNoTrackingAsync(cancellationToken);

        return settings?.WorkerImageConfiguration.ImageTag ?? WorkerImageConfiguration.Default.ImageTag;
    }

    public async Task<bool> GetWorkerImageBuildEnabledAsync(CancellationToken cancellationToken)
    {
        // WorkerImageConfiguration is stored as a JSON blob and cannot be projected
        // into a SQL column — the full entity must be loaded and the value read in memory.
        GlobalSettings? settings = await dbContext.FindGlobalSettingsNoTrackingAsync(cancellationToken);

        return settings?.WorkerImageConfiguration.BuildEnabled ?? WorkerImageConfiguration.Default.BuildEnabled;
    }

    public async Task<bool> GetNestedDockerEnabledAsync(CancellationToken cancellationToken)
    {
        bool? value = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => (bool?)s.NestedDockerEnabled)
            .FirstOrDefaultAsync(cancellationToken);

        return value ?? false;
    }

    public async Task<bool> GetSelfImprovementEnabledAsync(CancellationToken cancellationToken)
    {
        bool? value = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => (bool?)s.SelfImprovementEnabled)
            .FirstOrDefaultAsync(cancellationToken);

        return value ?? true;
    }

    public async Task<FoundryRepositorySetting> GetFoundryRepositoryIdAsync(CancellationToken cancellationToken)
    {
        Guid? repositoryId = await dbContext.QueryGlobalSettingsNoTracking()
            .Select(s => s.FoundryRepositoryId)
            .FirstOrDefaultAsync(cancellationToken);

        if (repositoryId is not { } id)
        {
            return new FoundryRepositorySetting.Unset();
        }

        return await monitoredRepositoryCheck.IsMonitoredAsync(id, cancellationToken)
            ? new FoundryRepositorySetting.Monitored(id)
            : new FoundryRepositorySetting.RepositoryRemoved(id);
    }

    public async Task<WorkerResourceLimitsSnapshot> GetWorkerResourceLimitsAsync(CancellationToken cancellationToken)
    {
        // WorkerResourceLimits is stored as a JSON blob and cannot be projected
        // into a SQL column — the full entity must be loaded and the value read in memory.
        GlobalSettings? settings = await dbContext.FindGlobalSettingsNoTrackingAsync(cancellationToken);

        WorkerResourceLimits limits = settings?.WorkerResourceLimits ?? WorkerResourceLimits.Default;
        return new WorkerResourceLimitsSnapshot(limits.MemoryLimitMb, limits.CpuLimit, limits.PidsLimit);
    }

    public async Task<ClaudeCodeSettingsSnapshot> GetClaudeCodeSettingsAsync(CancellationToken cancellationToken)
    {
        // ClaudeCodeSettings is stored as a JSON blob and cannot be projected
        // into a SQL column — the full entity must be loaded and the value read in memory.
        GlobalSettings? settings = await dbContext.FindGlobalSettingsNoTrackingAsync(cancellationToken);

        ClaudeCodeSettings claudeCode = settings?.ClaudeCodeSettings ?? ClaudeCodeSettings.Default;
        return new ClaudeCodeSettingsSnapshot(claudeCode.AdditionalDenyRules);
    }

    public async Task<IReadOnlyList<string>> GetAllowedProviderHostsAsync(CancellationToken cancellationToken)
    {
        // AllowedProviderHosts is stored as a JSON blob and cannot be projected
        // into a SQL column — the full entity must be loaded and the value read in memory.
        GlobalSettings? settings = await dbContext.FindGlobalSettingsNoTrackingAsync(cancellationToken);

        return settings?.AllowedProviderHosts ?? [];
    }

    public async Task<IReadOnlyList<string>> GetSettingsAtDefaultAsync(CancellationToken cancellationToken)
    {
        // Several settings are JSON blobs, so the comparison runs in memory on the loaded entity.
        GlobalSettings settings = await dbContext.FindGlobalSettingsNoTrackingAsync(cancellationToken)
            ?? GlobalSettings.Create();

        return settings.SettingsAtDefault();
    }
}
