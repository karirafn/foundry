using Foundry.Modules.Improvement.Domain.Schedule;
using Foundry.Shared.Infrastructure;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Measurements;

/// <summary>Measures the merged suggestions on the retrospective scheduler's cadence.</summary>
internal sealed class MeasurementScheduler(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<MeasurementScheduler> logger) : PeriodicBackgroundService(logger)
{
    protected override TimeSpan TickInterval => RetrospectiveScheduleRules.TickInterval;

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SuggestionMeasurement>()
            .MeasureAsync(timeProvider.GetUtcNow(), cancellationToken);
    }
}
