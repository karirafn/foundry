using System.Reflection;

using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Vetting;

/// <summary>
/// On start, moves every open suggestion that no vetting run upheld into vetting, so open means vetted. A suggestion with a
/// filing request pending stays open and is picked up on a later start once its filing fails; a second start finds nothing.
/// </summary>
internal sealed partial class UnvettedSuggestionRouter(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<UnvettedSuggestionRouter> logger) : IHostedLifecycleService
{
    public const string Reason = "routed through vetting";

    private const string DocGenerationEntryAssemblyName = "GetDocument.Insider";

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        // The build-time OpenAPI doc generation tool runs the app entry point with no database.
        if (Assembly.GetEntryAssembly()?.GetName().Name == DocGenerationEntryAssemblyName)
        {
            return;
        }

        await RouteAsync(cancellationToken);
    }

    private async Task RouteAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        IIntegrationEventDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IIntegrationEventDispatcher>();
        SuggestionUpdates updates = scope.ServiceProvider.GetRequiredService<SuggestionUpdates>();

        List<Suggestion> open = await dbContext.Set<Suggestion>()
            .Where(s => s.State == SuggestionState.Open)
            .ToListAsync(cancellationToken);

        DateTimeOffset now = timeProvider.GetUtcNow();
        int routed = 0;

        foreach (Suggestion suggestion in open.Where(s => !s.UpheldByVetting))
        {
            if (!suggestion.EnterVetting(now, Reason, workerRunId: null))
            {
                continue;
            }

            await dispatcher.DispatchAsync(suggestion.IntegrationEvents, cancellationToken);
            suggestion.ClearIntegrationEvents();
            routed++;
        }

        if (routed == 0)
        {
            return;
        }

        await updates.SaveAsync(cancellationToken);
        LogRouted(routed);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Routed {Count} open suggestions that no vetting run upheld through vetting")]
    private partial void LogRouted(int count);
}
