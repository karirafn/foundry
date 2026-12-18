using System.Text.Json;

using Foundry.IntegrationTests.Modules.Monitoring;
using Foundry.IntegrationTests.Smoke;
using Foundry.Modules.Credentials.Domain.Entities;
using Foundry.Modules.Credentials.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.HostProbe;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Dispatch;

// A claimed review run whose Publisher prepare outlasts the stale-start threshold: the sweep leaves the start the
// live starter owns alone, and the run becomes active once the prepare returns. Only the provider, Docker and the
// Publisher are faked; the starter and the sweep share the host's StartingRunOwnership.
public sealed class WhenAStartOutlastsTheStaleThreshold : IAsyncDisposable
{
    private const string Slug = "owner/repo";
    private const string BranchName = "feat/7-add-retries";
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/12";
    private const string HeadSha = "9e8d7c6b5a4f3e2d1c0b9a8f7e6d5c4b3a291807";
    private const string PatchIdValue = "0123456789012345678901234567890123456789";

    // Older than StaleStartingRunThreshold, as long as a Publisher prepare may legitimately take.
    private static readonly TimeSpan StartAge = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly FakeWorkerContainers _containers = new();
    private readonly BlockingPublisher _publisher = new();
    private readonly FoundryWebAppFactory _factory;

    public WhenAStartOutlastsTheStaleThreshold()
    {
        _factory = FoundryWebAppFactory.WithOverrides(services =>
        {
            services.RemoveAll<IIssueBlockerQueries>();
            services.AddSingleton<IIssueBlockerQueries>(new StubIssueBlockerQueries());
            services.RemoveAll<IPostExitProviderQueries>();
            services.AddSingleton<IPostExitProviderQueries>(new StubBranchWorkQueries());
            services.RemoveAll<IIssueContentQueries>();
            services.AddSingleton<IIssueContentQueries>(
                new StubIssueContentQueries(Result<IssueContent>.Ok(new IssueContent("Add retries", "Retry failed requests.", [], SpecHashFixtures.Any))));
            services.RemoveAll<ITrackerContextQueries>();
            services.AddSingleton<ITrackerContextQueries>(new StubTrackerContextQueries());
            services.RemoveAll<IWorkerOrchestrator>();
            services.AddSingleton<IWorkerOrchestrator>(_containers);
            services.RemoveAll<IPublisher>();
            services.AddSingleton<IPublisher>(_publisher);
            services.RemoveAll<IWorkerHostEntryResolver>();
            services.AddSingleton<IWorkerHostEntryResolver>(new FixedHostEntryResolver());
        });
        _ = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task WhileThePrepareRuns_TheSweepLeavesTheOwnedStartAndTheRunThenBecomesActive()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        // Arrange
        MonitoredRepositoryId repositoryId = await SeedEnvironmentAsync(ct);
        Issue issue = await SeedChecksPendingIssueAsync(repositoryId, ct);
        await HandleAsync(
            new ChecksVerdictResolved(repositoryId, issue.IssueNumber, "passed", [], HeadSha, ReviewPullRequests: true),
            ct);
        await HandleAsync(new WorkerCapacityAvailable(WorkerRunId.New()), ct);
        await HandleAsync(await ReadOutboxAsync<IssueClaimed>(ct), ct);

        using WorkerRunStarter starter = new(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            _factory.Services.GetRequiredService<WorkerRunStartSignal>(),
            _factory.Services.GetRequiredService<StartingRunOwnership>(),
            new FrozenClock(),
            NullLogger<WorkerRunStarter>.Instance);
        using StaleStartingRunService sweep = new(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            _factory.Services.GetRequiredService<StartingRunOwnership>(),
            NullLogger<StaleStartingRunService>.Instance);

        Task start = starter.TickForTest(ct);
        await _publisher.Entered.Task.WaitAsync(Patience, ct);
        WorkerRunId runId = (await GetRunAsync(ct)).Id;
        await BackdateAsync(runId, StartAge, ct);

        // Act — the sweep ticks while the prepare is still running
        await sweep.TickForTest(ct);

        // Assert
        (await GetRunAsync(ct)).ShouldBeOfType<StartingRun>();

        // Act — the prepare returns
        _publisher.Release.SetResult();
        await start.WaitAsync(Patience, ct);

        // Assert
        (await GetRunAsync(ct)).ShouldBeOfType<ActiveRun>();
    }

    private async Task<MonitoredRepositoryId> SeedEnvironmentAsync(CancellationToken ct)
    {
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory, token: "ghp" + "_test_stale_start");
        Guid repositoryId = await RepositorySeeder.SeedRepositoryAsync(_factory, accountId, slug: Slug);
        await AccountSeeder.SetOwnerNamespacesAsync(_factory, accountId, "owner");
        await RepositoryEligibilitySeeder.SetEligibleAsync(_factory, repositoryId);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            ClaudeAccount account = ClaudeAccount.Create();
            account.SetAuthMode(new AuthMode.ApiKey(new ApiKeyCredential.Present("stale-start-api-key")));
            dbContext.Set<ClaudeAccount>().Add(account);
            await dbContext.SaveChangesAsync(ct);
        }

        WorkerRoleCatalogContent content = WorkerRoleCatalogReader.ReadFromDirectory(FindWorkersDirectory())
            .ShouldBeOfType<Result<WorkerRoleCatalogContent>.Success>().Value;
        _factory.Services.GetRequiredService<IWorkerRoleCatalogStore>().Publish(new WorkerRoleCatalog(
            content,
            new WorkerImageProvenance("foundry-worker:test", ImageId: null, DateTimeOffset.UnixEpoch, Commit: null, Verified: true)));

        return MonitoredRepositoryId.From(repositoryId);
    }

    private async Task<Issue> SeedChecksPendingIssueAsync(MonitoredRepositoryId repositoryId, CancellationToken ct)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(7)
            .WithTitle("Add retries")
            .WithLabels(["foundry"])
            .WithBranchName(BranchName)
            .WithPullRequestUrl(PullRequestUrl)
            .WithFeedbackCutoffAt(DateTimeOffset.UtcNow.AddDays(1))
            .ChecksPending();

        dbContext.Set<Issue>().Add(checksPending);
        await dbContext.SaveChangesAsync(ct);
        return checksPending;
    }

    // StartingRun.CreatedAt has a private setter, and the sweep compares it with the wall clock.
    private async Task BackdateAsync(WorkerRunId runId, TimeSpan age, CancellationToken ct)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        DateTimeOffset createdAt = DateTimeOffset.UtcNow - age;
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE worker_runs SET created_at = {createdAt:O} WHERE id = {runId.Value}",
            ct);
    }

    private async Task HandleAsync<TEvent>(TEvent @event, CancellationToken ct)
        where TEvent : IIntegrationEvent
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<TEvent>>().HandleAsync(@event, ct);
    }

    private async Task<TEvent> ReadOutboxAsync<TEvent>(CancellationToken ct)
        where TEvent : class
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        List<OutboxMessage> messages = await dbContext.Set<OutboxMessage>().AsNoTracking().ToListAsync(ct);
        OutboxMessage message = messages.Single(candidate => candidate.Type.Contains(typeof(TEvent).Name, StringComparison.Ordinal));

        return JsonSerializer.Deserialize<TEvent>(message.Payload, OutboxSerializerOptions.Default).ShouldNotBeNull();
    }

    private async Task<WorkerRun> GetRunAsync(CancellationToken ct)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        return await dbContext.Set<WorkerRun>().AsNoTracking().SingleAsync(ct);
    }

    private static string FindWorkersDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Foundry.slnx")))
        {
            directory = directory.Parent;
        }

        return directory is null
            ? throw new InvalidOperationException($"No Foundry.slnx found above {AppContext.BaseDirectory}.")
            : Path.Combine(directory.FullName, "workers");
    }

    /// <summary>Holds every prepare until <see cref="Release"/> completes, then prepares a review packet with no manifest change.</summary>
    private sealed class BlockingPublisher : IPublisher
    {
        private static readonly CommitSha DefaultBranchHead = CommitSha.From("0123456789abcdef0123456789abcdef01234567");

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PrepareOutcome> PrepareAsync(PrepareRequest request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            ReviewPacketFacts? packet = request.Review is null
                ? null
                : new ReviewPacketFacts([new ChangedPath(ChangeStatus.Modified, "src/Retry.cs")], PatchId.From(PatchIdValue));

            return new PrepareOutcome.Prepared(new RunBase(DefaultBranchHead, RunBranchHead: null), packet);
        }

        public Task<AuditPrepareOutcome> PrepareAuditAsync(AuditPrepareRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<PublishResult>(new PublishResult.NothingToPublish());

        public Task<HostProbeOutcome> ProbeAsync(HostProbeRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<HostProbeOutcome>(new HostProbeOutcome.Reachable());

        public Task<RebaseOutcome> RebaseAsync(RebaseRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<RebaseOutcome>(new RebaseOutcome.UpToDate());

        public Task<Foundry.Modules.Workers.Features.Publisher.Restore.RestoreOutcome> RestoreAsync(
            Foundry.Modules.Workers.Features.Publisher.Restore.RestoreRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>A clock that never moves, so the starter's start deadline cannot fire during the test.</summary>
    private sealed class FrozenClock : TimeProvider
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new NeverFiringTimer();

        private sealed class NeverFiringTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class FixedHostEntryResolver : IWorkerHostEntryResolver
    {
        public Task<string> ResolveAsync(CancellationToken cancellationToken) =>
            Task.FromResult("host.docker.internal:host-gateway");
    }
}
