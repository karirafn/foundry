using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;

namespace Foundry.UnitTests.Fakes.Monitoring;

/// <summary>
/// Minimal stub of <see cref="IGlobalSettingsQueries"/> for host-guard tests.
/// Only <see cref="GetAllowedProviderHostsAsync"/> is meaningful — all other methods
/// return safe defaults and should not be called in guard-focused tests.
/// </summary>
internal sealed class StubGlobalSettingsQueries(IReadOnlyList<string> allowedHosts) : IGlobalSettingsQueries
{
    public Task<WorkerResourceLimitsSnapshot> GetWorkerResourceLimitsAsync(CancellationToken cancellationToken)
        => Task.FromResult(new WorkerResourceLimitsSnapshot(8192, 2.0, 512));

    public Task<ClaudeCodeSettingsSnapshot> GetClaudeCodeSettingsAsync(CancellationToken cancellationToken)

        => Task.FromResult(new ClaudeCodeSettingsSnapshot([]));

    public Task<IReadOnlyList<string>> GetAllowedProviderHostsAsync(CancellationToken cancellationToken)
        => Task.FromResult(allowedHosts);

    public Task<GlobalSettingsSummary?> GetSettingsAsync(CancellationToken cancellationToken)
        => Task.FromResult<GlobalSettingsSummary?>(null);

    public Task<int> GetMaxConcurrentAsync(CancellationToken cancellationToken)
        => Task.FromResult(1);

    public Task<int> GetTimeoutMinutesAsync(CancellationToken cancellationToken)
        => Task.FromResult(60);

    public Task<int> GetProbeIntervalMinutesAsync(CancellationToken cancellationToken)
        => Task.FromResult(60);

    public Task<int> GetPollIntervalSecondsAsync(CancellationToken cancellationToken)
        => Task.FromResult(30);


    public Task<TimeSpan> GetAwaitingInputReminderDelayAsync(CancellationToken cancellationToken)

        => Task.FromResult(TimeSpan.FromDays(3));


    public Task<bool> GetAutoResumeOnUsageResetAsync(CancellationToken cancellationToken)
        => Task.FromResult(true);

    public ImageBuildStatus ImageBuildStatus { get; set; } = ImageBuildStatus.Idle;

    public bool NestedDockerEnabled { get; set; }

    public Task<ImageBuildStatus> GetImageBuildStatusAsync(CancellationToken cancellationToken)
        => Task.FromResult(ImageBuildStatus);

    public Task<string> GetWorkerImageTagAsync(CancellationToken cancellationToken)
        => Task.FromResult(string.Empty);

    public Task<bool> GetWorkerImageBuildEnabledAsync(CancellationToken cancellationToken)
        => Task.FromResult(false);

    public Task<bool> GetSelfImprovementEnabledAsync(CancellationToken cancellationToken)
        => Task.FromResult(true);

    public Task<FoundryRepositorySetting> GetFoundryRepositoryIdAsync(CancellationToken cancellationToken)
        => Task.FromResult<FoundryRepositorySetting>(new FoundryRepositorySetting.Unset());

    public Task<IReadOnlyList<string>> GetSettingsAtDefaultAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<string>>([]);

    public Task<bool> GetNestedDockerEnabledAsync(CancellationToken cancellationToken)
        => Task.FromResult(NestedDockerEnabled);
}
