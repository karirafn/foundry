using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;

namespace Foundry.Testing;

/// <summary>
/// Null implementation of <see cref="IGlobalSettingsQueries"/> for unit tests that do not
/// exercise global-settings-dependent logic. Returns safe defaults: max concurrent =
/// <see cref="int.MaxValue"/> (no global cap), all other values zero or empty.
/// </summary>
public sealed class NullGlobalSettingsQueries(
    bool selfImprovementEnabled = true,
    FoundryRepositorySetting? foundryRepository = null) : IGlobalSettingsQueries
{
    public Task<GlobalSettingsSummary?> GetSettingsAsync(CancellationToken cancellationToken)
        => Task.FromResult<GlobalSettingsSummary?>(null);

    public Task<int> GetMaxConcurrentAsync(CancellationToken cancellationToken)
        => Task.FromResult(int.MaxValue);

    public Task<int> GetTimeoutMinutesAsync(CancellationToken cancellationToken)
        => Task.FromResult(0);

    public Task<int> GetProbeIntervalMinutesAsync(CancellationToken cancellationToken)
        => Task.FromResult(0);

    public Task<int> GetPollIntervalSecondsAsync(CancellationToken cancellationToken)
        => Task.FromResult(0);


    public Task<TimeSpan> GetAwaitingInputReminderDelayAsync(CancellationToken cancellationToken)

        => Task.FromResult(TimeSpan.FromDays(3));


    public Task<bool> GetAutoResumeOnUsageResetAsync(CancellationToken cancellationToken)
        => Task.FromResult(true);

    public Task<ImageBuildStatus> GetImageBuildStatusAsync(CancellationToken cancellationToken)
        => Task.FromResult(ImageBuildStatus.Idle);

    public Task<string> GetWorkerImageTagAsync(CancellationToken cancellationToken)
        => Task.FromResult("foundry-worker:local");

    public Task<bool> GetWorkerImageBuildEnabledAsync(CancellationToken cancellationToken)
        => Task.FromResult(false);

    public Task<bool> GetSelfImprovementEnabledAsync(CancellationToken cancellationToken)
        => Task.FromResult(selfImprovementEnabled);

    public Task<FoundryRepositorySetting> GetFoundryRepositoryIdAsync(CancellationToken cancellationToken)
        => Task.FromResult(foundryRepository ?? new FoundryRepositorySetting.Unset());

    public Task<IReadOnlyList<string>> GetSettingsAtDefaultAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<string>>([]);

    public Task<bool> GetNestedDockerEnabledAsync(CancellationToken cancellationToken)
        => Task.FromResult(false);

    public Task<WorkerResourceLimitsSnapshot> GetWorkerResourceLimitsAsync(CancellationToken cancellationToken)
        => Task.FromResult(new WorkerResourceLimitsSnapshot(8192, 2.0, 512));

    public Task<ClaudeCodeSettingsSnapshot> GetClaudeCodeSettingsAsync(CancellationToken cancellationToken)

        => Task.FromResult(new ClaudeCodeSettingsSnapshot([]));

    public Task<IReadOnlyList<string>> GetAllowedProviderHostsAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<string>>([]);
}
