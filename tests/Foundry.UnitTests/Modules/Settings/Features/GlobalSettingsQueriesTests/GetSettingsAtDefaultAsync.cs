using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Settings.Domain.ValueObjects;
using Foundry.Modules.Settings.Features;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Settings.Features.GlobalSettingsQueriesTests;

public sealed class GetSettingsAtDefaultAsync : IAsyncDisposable
{
    private static readonly string[] AllSettings =
    [
        "max_concurrent",
        "timeout_minutes",
        "probe_interval_minutes",
        "poll_interval_seconds",
        "backstop_interval_minutes",
        "awaiting_input_reminder_delay_hours",
        "auto_resume_on_usage_reset",
        "self_improvement_enabled",
        "nested_docker_enabled",
        "webhook_public_base_url",
        "allowed_provider_hosts",
        "worker_resource_limits",
        "claude_code_settings",
        "worker_image_configuration",
    ];

    private readonly SqliteConnection _connection;

    public GetSettingsAtDefaultAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private async Task<IReadOnlyList<string>> QueryAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        GlobalSettingsQueries sut = new(dbContext, new StubWebhookIngressProbe(), new NullDispatchPauseQueries(), MonitoredRepositoryChecks.Over(dbContext));
        return await sut.GetSettingsAtDefaultAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedAsync(GlobalSettings settings)
    {
        await using FoundryDbContext seedDb = CreateDbContext();
        seedDb.Set<GlobalSettings>().Add(settings);
        await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenNoSettingsExist_ReturnsEverySetting()
    {
        // Act
        IReadOnlyList<string> result = await QueryAsync();

        // Assert
        result.ShouldBe(AllSettings, ignoreOrder: true);
    }

    [Fact]
    public async Task WhenEverySettingIsAtItsDefault_ReturnsEverySetting()
    {
        // Arrange
        await SeedAsync(GlobalSettings.Create());

        // Act
        IReadOnlyList<string> result = await QueryAsync();

        // Assert
        result.ShouldBe(AllSettings, ignoreOrder: true);
    }

    [Fact]
    public async Task WhenSettingsAreChanged_LeavesThemOut()
    {
        // Arrange
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateLimits(maxConcurrent: 3, timeoutMinutes: 120);
        settings.UpdateProbeInterval(30);
        settings.UpdatePollInterval(60);
        settings.UpdateWebhookSettings("https://foundry.example.com", backstopIntervalMinutes: 30);
        settings.UpdateAwaitingInputReminderDelay(24);
        settings.UpdateDispatchSettings(autoResume: false);
        settings.UpdateSelfImprovement(false);
        settings.UpdateNestedDocker(true);
        settings.UpdateAllowedProviderHosts(["git.example.com"]);
        settings.UpdateWorkerEnvironment(WorkerResourceLimits.Create(4096, 2.0, 512).Match(v => v, e => throw new InvalidOperationException(e.Message)));
        settings.UpdateClaudeCodeSettings(ClaudeCodeSettings.Create(["Bash(rm:*)"]).Match(v => v, e => throw new InvalidOperationException(e.Message)));
        settings.UpdateWorkerImageConfiguration(WorkerImageConfiguration.Create("custom", buildEnabled: true).Match(v => v, e => throw new InvalidOperationException(e.Message)));
        await SeedAsync(settings);

        // Act
        IReadOnlyList<string> result = await QueryAsync();

        // Assert
        result.ShouldBe(["timeout_minutes"]);
    }
}
