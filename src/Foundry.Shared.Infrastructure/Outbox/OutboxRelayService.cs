using System.Text.Json;

using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Shared.Infrastructure.Outbox;

internal sealed class OutboxRelayService(
    IServiceScopeFactory scopeFactory,
    OutboxOptions options,
    TimeProvider timeProvider,
    ISystemNotificationBroadcaster broadcaster,
    ILogger<OutboxRelayService> logger) : PeriodicBackgroundService(logger)
{
    private readonly OutboxOptions _options = options;
    private DateTimeOffset _lastPruneAt = DateTimeOffset.MinValue;

    protected override TimeSpan TickInterval => _options.TickInterval;

    /// <summary>
    /// Exposes <see cref="TickAsync"/> for direct invocation in unit tests without
    /// spinning up the full <see cref="PeriodicBackgroundService.ExecuteAsync"/> loop.
    /// </summary>
    internal Task TickForTest(CancellationToken cancellationToken) => TickAsync(cancellationToken);

    protected override async Task TickAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();

        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        IIntegrationEventProcessor processor = scope.ServiceProvider.GetRequiredService<IIntegrationEventProcessor>();
        IntegrationEventCollector collector = scope.ServiceProvider.GetRequiredService<IntegrationEventCollector>();

        List<OutboxMessage> batch = await dbContext.FindUnpublishedBatchAsync(
            _options.BatchSize,
            _options.MaxAttempts,
            timeProvider.GetUtcNow(),
            cancellationToken);

        foreach (OutboxMessage message in batch)
        {
            await ProcessMessageAsync(dbContext, processor, collector, message, cancellationToken);
        }

        await RunRetentionSweepIfDueAsync(dbContext, cancellationToken);
    }

    private async Task RunRetentionSweepIfDueAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();

        if (now - _lastPruneAt < _options.RetentionSweepInterval)
        {
            return;
        }

        DateTimeOffset olderThan = now - _options.RetentionWindow;

        int outboxDeleted = await dbContext.PrunePublishedAsync(olderThan, cancellationToken);
        int inboxDeleted = await dbContext.PruneProcessedEventsAsync(olderThan, _options.InboxPruneBatchSize, cancellationToken);

        // The outbox prune is unbounded: its volume is bounded above by the delivery batch size
        // and the retention window, so it always drains in one pass and needs no batching.
        // The inbox prune is the batched one — processed_events accumulates independently of
        // delivery and can grow without bound. The rearm keys on the inbox fill alone: a full
        // inbox batch leaves _lastPruneAt unadvanced so the next tick drains the next batch
        // immediately; an underfull batch means the backlog is exhausted and the throttle is
        // restored.
        if (inboxDeleted < _options.InboxPruneBatchSize)
        {
            _lastPruneAt = now;
        }

        if (outboxDeleted > 0)
        {
            logger.LogInformation(
                "Outbox retention sweep deleted {Count} published message(s) older than {OlderThan:O}.",
                outboxDeleted,
                olderThan);
        }

        if (inboxDeleted > 0)
        {
            logger.LogInformation(
                "Inbox retention sweep deleted {Count} processed event(s) older than {OlderThan:O}.",
                inboxDeleted,
                olderThan);
        }
    }

    private async Task ProcessMessageAsync(
        DbContext dbContext,
        IIntegrationEventProcessor processor,
        IntegrationEventCollector collector,
        OutboxMessage message,
        CancellationToken cancellationToken)
    {
        AttachIfDetached(dbContext, message);

        Type? eventType = Type.GetType(message.Type);

        if (eventType is null)
        {
            await RecordFailureAsync(dbContext, message, $"Cannot resolve type '{message.Type}'. The assembly may have been renamed or the type deleted.", cancellationToken);
            logger.LogWarning(
                "Outbox message {MessageId} has an unresolvable type '{Type}'; dead-lettering.",
                message.Id,
                message.Type);
            return;
        }

        if (!typeof(IIntegrationEvent).IsAssignableFrom(eventType))
        {
            await RecordFailureAsync(dbContext, message, $"Type '{message.Type}' does not implement IIntegrationEvent.", cancellationToken);
            logger.LogWarning(
                "Outbox message {MessageId} resolved to non-event type '{Type}'; dead-lettering.",
                message.Id,
                message.Type);
            return;
        }

        IIntegrationEvent? @event;

        try
        {
            @event = (IIntegrationEvent?)JsonSerializer.Deserialize(message.Payload, eventType, OutboxSerializerOptions.Default);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await RecordFailureAsync(dbContext, message, $"Deserialization failed: {ex.Message}", cancellationToken);
            logger.LogWarning(
                ex,
                "Outbox message {MessageId} failed to deserialize as '{Type}'; dead-lettering.",
                message.Id,
                message.Type);
            return;
        }

        if (@event is null)
        {
            await RecordFailureAsync(dbContext, message, "Deserialization returned null.", cancellationToken);
            logger.LogWarning(
                "Outbox message {MessageId} deserialized to null; dead-lettering.",
                message.Id);
            return;
        }

        try
        {
            await processor.ProcessAsync(message.Id, @event, cancellationToken);

            // The processor may clear the shared change tracker (e.g. after a handled save conflict),
            // which detaches the message; marking a detached entity published saves nothing.
            AttachIfDetached(dbContext, message);
            message.MarkPublished(timeProvider.GetUtcNow());
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The handler shares this scope's DbContext and collector. Whatever it left behind
            // (tracked entities whose save failed, outbox rows already drained into the tracker,
            // events still pending) must not be committed with the failure record, and a tracked
            // entity that fails to save would make the failure save throw too, wedging the relay.
            dbContext.ChangeTracker.Clear();
            collector.DiscardPending();
            AttachIfDetached(dbContext, message);

            await RecordFailureAsync(dbContext, message, DescribeChain(ex), cancellationToken);
            logger.LogWarning(
                ex,
                "Outbox message {MessageId} processor threw; attempt {Attempts} of {MaxAttempts}.",
                message.Id,
                message.Attempts,
                _options.MaxAttempts);
        }
    }

    private async Task RecordFailureAsync(
        DbContext dbContext,
        OutboxMessage message,
        string error,
        CancellationToken cancellationToken)
    {
        message.RecordFailure(error, timeProvider.GetUtcNow(), _options);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Only the last failure turns the row into a dead letter. A replayed row that is delivered changes no count,
        // because the replay already took it out of the dead letters.
        if (message.Attempts >= _options.MaxAttempts)
        {
            await BroadcastDeadLettersAsync(dbContext, cancellationToken);
        }
    }

    private async Task BroadcastDeadLettersAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<OutboxDeadLetterCount> counts =
                await new OutboxDeadLetterQueries(dbContext, _options).GetDeadLetterCountsAsync(cancellationToken);
            await broadcaster.SendAsync(OutboxDeadLetterNotification.Notification(counts), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The banner is a convenience: the failure is already recorded, and the next page load reads the count.
            logger.LogWarning(ex, "Could not broadcast the dead-letter banner.");
        }
    }

    // A save failure's own message is often only "See the inner exception for details", so the
    // stored error walks the whole chain, depth first, outermost first.
    private static string DescribeChain(Exception exception)
    {
        List<string> parts = [];
        Describe(exception, parts);
        return string.Join(" ---> ", parts);
    }

    private static void Describe(Exception exception, List<string> parts)
    {
        string typeName = exception.GetType().Name;
        parts.Add(string.IsNullOrWhiteSpace(exception.Message) ? typeName : $"{typeName}: {exception.Message}");

        if (exception is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.InnerExceptions)
            {
                Describe(inner, parts);
            }

            return;
        }

        if (exception.InnerException is not null)
        {
            Describe(exception.InnerException, parts);
        }
    }

    private static void AttachIfDetached(DbContext dbContext, OutboxMessage message)
    {
        if (dbContext.Entry(message).State == EntityState.Detached)
        {
            dbContext.Attach(message);
        }
    }
}
