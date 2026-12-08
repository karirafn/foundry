using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Schedule;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Improvement.Scheduling;

/// <summary>
/// The composed host with a clock the test moves and a dispatch queue the test fills; the scheduler, the run-now
/// handler, the finished-issue count and the database are real.
/// </summary>
public abstract class RetrospectiveScheduleHost : IAsyncDisposable
{
    protected static readonly DateTimeOffset Start = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private int _nextIssueNumber = 1;

    protected RetrospectiveScheduleHost()
    {
        Factory = FoundryWebAppFactory.WithOverrides(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IDispatchQueueQueries>();
            services.AddSingleton<IDispatchQueueQueries>(Queue);
        });
        Client = Factory.CreateClient();
        Scheduler = Factory.Services.GetRequiredService<RetrospectiveScheduler>();
    }

    protected MovableClock Clock { get; } = new(Start);

    protected StubDispatchQueueQueries Queue { get; } = new();

    protected FoundryWebAppFactory Factory { get; }

    protected HttpClient Client { get; }

    /// <summary>The scheduler of the running process; <see cref="Restart"/> replaces it as a new process would.</summary>
    private protected RetrospectiveScheduler Scheduler { get; private set; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await ((IAsyncDisposable)Factory).DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected Task TickAsync() => Scheduler.ExecuteTickAsync(Ct);

    protected void Restart() =>
        Scheduler = new RetrospectiveScheduler(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Clock,
            NullLogger<RetrospectiveScheduler>.Instance);

    /// <summary>Stores <paramref name="count"/> issues that completed at <paramref name="at"/>.</summary>
    protected async Task FinishIssuesAsync(int count, DateTimeOffset at)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        for (int i = 0; i < count; i++)
        {
            dbContext.Set<Issue>().Add(new IssueBuilder()
                .WithMonitoredRepositoryId(MonitoredRepositoryId.New())
                .WithIssueNumber(_nextIssueNumber++)
                .WithCompletedAt(at)
                .Completed());
        }

        await dbContext.SaveChangesAsync(Ct);
    }

    private protected async Task<List<Audit>> AuditsAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        return await dbContext.Set<Audit>().AsNoTracking().ToListAsync(Ct);
    }

    /// <summary>Ends every running audit as completed at the clock's time.</summary>
    protected async Task CompleteRunningAuditsAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        foreach (Audit audit in await dbContext.Set<Audit>().Where(a => a.EndedAt == null).ToListAsync(Ct))
        {
            audit.Complete(Guid.NewGuid(), commit: null, "Nothing to change.", [], new AuditCounts(0, 0, 0, 0, 0), Clock.GetUtcNow());
        }

        await dbContext.SaveChangesAsync(Ct);
    }

    /// <summary>Moves every running audit by <paramref name="change"/>, as the run's event handlers would.</summary>
    private protected async Task ChangeRunningAuditsAsync(Action<Audit> change)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        foreach (Audit audit in await dbContext.Set<Audit>().Where(a => a.EndedAt == null).ToListAsync(Ct))
        {
            change(audit);
        }

        await dbContext.SaveChangesAsync(Ct);
    }

    private protected async Task<RetrospectiveSchedule?> ScheduleAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        return await dbContext.Set<RetrospectiveSchedule>().AsNoTracking().SingleOrDefaultAsync(Ct);
    }

    protected async Task SetSelfImprovementAsync(bool enabled)
    {
        // SettingsSeeder is a hosted service and is removed in tests, so the settings row is seeded here.
        using IServiceScope scope = Factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        GlobalSettings? settings = await dbContext.Set<GlobalSettings>().SingleOrDefaultAsync(Ct);
        if (settings is null)
        {
            settings = GlobalSettings.Create();
            dbContext.Set<GlobalSettings>().Add(settings);
        }

        settings.UpdateSelfImprovement(enabled);
        await dbContext.SaveChangesAsync(Ct);
    }

    protected sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    protected sealed class StubDispatchQueueQueries : IDispatchQueueQueries
    {
        public bool HasCandidate { get; set; }

        public Task<bool> HasDispatchCandidateAsync(CancellationToken cancellationToken) => Task.FromResult(HasCandidate);
    }
}
