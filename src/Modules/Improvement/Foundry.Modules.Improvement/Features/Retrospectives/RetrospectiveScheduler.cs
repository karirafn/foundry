using Foundry.Modules.Improvement.Domain.Schedule;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>
/// Opens the weekly audit: once one is due (<see cref="RetrospectiveScheduleRules.IsDue"/>) and Self-improvement is on,
/// it waits for a quiet dispatch queue so the audit does not take a slot from queued work, and starts anyway after
/// <see cref="RetrospectiveScheduleRules.QuietWaitLimit"/> of Foundry running time. The wait is counted only between two
/// ticks of this process, so time while Foundry is stopped is never counted, and it is persisted every tick.
/// </summary>
internal sealed class RetrospectiveScheduler(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<RetrospectiveScheduler> logger) : PeriodicBackgroundService(logger)
{
    // The previous tick of this process that counted the wait; null after a start and whenever a tick did not count.
    private DateTimeOffset? _previousWaitingTick;

    protected override TimeSpan TickInterval => RetrospectiveScheduleRules.TickInterval;

    protected override Task TickAsync(CancellationToken cancellationToken) => ExecuteTickAsync(cancellationToken);

    internal async Task ExecuteTickAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset? previousWaitingTick = _previousWaitingTick;
        _previousWaitingTick = null;

        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        if (await dbContext.IsAuditRunningAsync(cancellationToken))
        {
            return;
        }

        DateTimeOffset? lastAuditAt = await dbContext.LatestStartedAtAsync(cancellationToken);
        int finishedSince = await scope.ServiceProvider.GetRequiredService<IIssueMetricsQueries>()
            .CountFinishedIssuesAsync(lastAuditAt, cancellationToken);
        RetrospectiveSchedule schedule = await dbContext.ScheduleAsync(cancellationToken);

        if (!RetrospectiveScheduleRules.IsDue(lastAuditAt, finishedSince, now))
        {
            schedule.Reset();
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        schedule.MarkDue(now);

        // While the switch is off the due state is kept, so turning it on starts one overdue audit.
        if (!await scope.ServiceProvider.GetRequiredService<IGlobalSettingsQueries>().GetSelfImprovementEnabledAsync(cancellationToken))
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        if (previousWaitingTick is { } previous)
        {
            schedule.AddWaitedTime(now - previous);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        _previousWaitingTick = now;

        bool queueIsQuiet = !await scope.ServiceProvider.GetRequiredService<IDispatchQueueQueries>()
            .HasDispatchCandidateAsync(cancellationToken);

        if (!queueIsQuiet && !schedule.QuietWaitExpired)
        {
            return;
        }

        logger.LogInformation(
            "Starting the scheduled audit, due since {DueSince}: the queue is quiet ({QueueIsQuiet}) or the audit waited {DueRunningTime} of running time.",
            schedule.DueSince,
            queueIsQuiet,
            schedule.DueRunningTime);

        Result<RunRetrospective.Response> result = await scope.ServiceProvider
            .GetRequiredService<ICommandHandler<RunRetrospective.Command, RunRetrospective.Response>>()
            .HandleAsync(new RunRetrospective.Command(), cancellationToken);

        if (result is not Result<RunRetrospective.Response>.Failure { Error: { } error })
        {
            _previousWaitingTick = null;
            return;
        }

        // A run-now audit opened meanwhile, or the switch was just turned off: the next tick decides again.
        if (error.Code is RetrospectiveErrors.AuditRunningCode or RetrospectiveErrors.SelfImprovementOffCode)
        {
            return;
        }

        logger.LogWarning("The scheduled audit did not start ({ErrorCode}): {ErrorMessage}", error.Code, error.Message);
    }
}
