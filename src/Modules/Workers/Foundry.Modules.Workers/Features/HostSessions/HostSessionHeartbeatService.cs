using System.Reflection;

using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Workers.Features.HostSessions;

/// <summary>
/// Records this process's Host Session: the first tick, run at startup, opens a new session, each later tick moves its
/// <see cref="HostSession.LastSeenAt"/> to now, and stopping records one last heartbeat. Sessions of earlier processes
/// are never touched, so a session left by a crash keeps its last heartbeat as its end.
/// </summary>
internal sealed class HostSessionHeartbeatService : PeriodicBackgroundService
{
    private const string DocGenerationEntryAssemblyName = "GetDocument.Insider";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HostSessionHeartbeatService> _log;
    private HostSessionId? _sessionId;

    // Explicit constructor required — PeriodicBackgroundService has a protected constructor,
    // so primary constructors are not available here.
    public HostSessionHeartbeatService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<HostSessionHeartbeatService> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _log = logger;
    }

    protected override TimeSpan TickInterval => Interval;

    // Opening the session in a guarded tick rather than before the loop means a failed open is logged and retried on
    // the next tick instead of stopping the host.
    protected override bool RunTickOnStartup => true;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // The build-time OpenAPI doc generation tool runs the app with no database to read from.
        Assembly.GetEntryAssembly()?.GetName().Name == DocGenerationEntryAssemblyName
            ? Task.CompletedTask
            : base.ExecuteAsync(stoppingToken);

    protected override string ServiceName => nameof(HostSessionHeartbeatService);

    /// <summary>
    /// Exposes <see cref="TickAsync"/> for direct invocation in unit tests without
    /// spinning up the full <see cref="PeriodicBackgroundService.ExecuteAsync"/> loop.
    /// </summary>
    internal Task TickForTest(CancellationToken cancellationToken) => TickAsync(cancellationToken);

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_sessionId is { } id)
            {
                await HeartbeatAsync(id, cancellationToken);
            }
        }
#pragma warning disable CA1031 // A failed last heartbeat must not keep the host from stopping; the session then ends at its previous heartbeat.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _log.LogWarning(ex, "The last host session heartbeat failed on shutdown.");
        }
        finally
        {
            await base.StopAsync(cancellationToken);
        }
    }

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        if (_sessionId is { } id)
        {
            await HeartbeatAsync(id, cancellationToken);
            return;
        }

        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();

        HostSession session = HostSession.Open(_timeProvider.GetUtcNow());
        db.Set<HostSession>().Add(session);
        await db.SaveChangesAsync(cancellationToken);

        _sessionId = session.Id;
        _log.LogInformation("Opened host session {SessionId} at {StartedAt:O}.", session.Id.Value, session.StartedAt);
    }

    private async Task HeartbeatAsync(HostSessionId id, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();

        HostSession session = await db.Set<HostSession>().SingleAsync(s => s.Id == id, cancellationToken);
        session.Heartbeat(_timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }
}
