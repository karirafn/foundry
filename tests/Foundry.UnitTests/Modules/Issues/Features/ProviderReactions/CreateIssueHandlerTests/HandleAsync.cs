using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.ProviderReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.ProviderReactions.CreateIssueHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenIssueDetectedEventReceived_QueuesItForTriage()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        IssueDetected @event = new(
            MonitoredRepositoryId: repositoryId,
            IssueNumber: 42,
            Title: "Fix the bug",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/42",
            Labels: ["bug"],
            IssueKindLabel: "bug",
            DetectedAt: DateTimeOffset.UtcNow);

        IIntegrationEventHandler<IssueDetected> sut = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);

        // Act
        await sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        TriageQueuedIssue detected = _dbContext.Set<Issue>()
            .OfType<TriageQueuedIssue>()
            .ShouldHaveSingleItem();
        detected.ShouldSatisfyAllConditions(
            () => detected.MonitoredRepositoryId.ShouldBe(repositoryId),
            () => detected.IssueNumber.ShouldBe(42),
            () => detected.Title.ShouldBe("Fix the bug"),
            () => detected.Labels.ShouldBe(["bug"]));
    }

    [Fact]
    public async Task WhenIssueDetectedWithBugKindLabel_ClassifiesAsLabelledBug()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        IssueDetected @event = new(
            MonitoredRepositoryId: repositoryId,
            IssueNumber: 1,
            Title: "Bug fix",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/1",
            Labels: ["bug"],
            IssueKindLabel: "bug",
            DetectedAt: DateTimeOffset.UtcNow);

        IIntegrationEventHandler<IssueDetected> sut = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);

        // Act
        await sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        TriageQueuedIssue detected = _dbContext.Set<Issue>()
            .OfType<TriageQueuedIssue>()
            .ShouldHaveSingleItem();
        detected.KindClassification.ShouldBe(new KindClassification.Labelled(IssueKind.Bug));
    }

    [Fact]
    public async Task WhenIssueDetectedWithoutKindLabel_ClassifiesAsUnclassified()
    {
        // Arrange
        IssueDetected @event = new(
            MonitoredRepositoryId: MonitoredRepositoryId.New(),
            IssueNumber: 1,
            Title: "Something",
            Author: "octocat",
            Url: "https://github.com/owner/repo/issues/1",
            Labels: ["foundry"],
            IssueKindLabel: null,
            DetectedAt: DateTimeOffset.UtcNow);

        IIntegrationEventHandler<IssueDetected> sut = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);

        // Act
        await sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        TriageQueuedIssue detected = _dbContext.Set<Issue>()
            .OfType<TriageQueuedIssue>()
            .ShouldHaveSingleItem();
        detected.KindClassification.ShouldBe(KindClassification.Unclassified);
    }

    [Fact]
    public async Task WhenIssueDetectedEventReceived_MapsAuthorAndUrl()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        IssueDetected @event = new(
            MonitoredRepositoryId: repositoryId,
            IssueNumber: 7,
            Title: "New issue",
            Author: "user",
            Url: "https://github.com/owner/repo/issues/7",
            Labels: [],
            IssueKindLabel: "feature",
            DetectedAt: DateTimeOffset.UtcNow);

        IIntegrationEventHandler<IssueDetected> sut = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);

        // Act
        await sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        TriageQueuedIssue detected = _dbContext.Set<Issue>()
            .OfType<TriageQueuedIssue>()
            .ShouldHaveSingleItem();
        detected.ShouldSatisfyAllConditions(
            () => detected.MonitoredRepositoryId.ShouldBe(repositoryId),
            () => detected.IssueNumber.ShouldBe(7),
            () => detected.Author.Value.ShouldBe("user"),
            () => detected.Url.Value.ToString().ShouldBe("https://github.com/owner/repo/issues/7"));
    }

    [Fact]
    public async Task WhenTheIssueWasAlreadyDetected_ARepeatedIssueDetectedChangesNothing()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        IIntegrationEventHandler<IssueDetected> first = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);
        await first.HandleAsync(Detected(repositoryId, 42, "Original title"), CancellationToken.None);
        CapturingDomainEventDispatcher dispatcher = new();
        IIntegrationEventHandler<IssueDetected> sut = new CreateIssueHandler(_dbContext, dispatcher, TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);

        // Act
        await sut.HandleAsync(Detected(repositoryId, 42, "Repeated title"), CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue issue = _dbContext.Set<Issue>().ShouldHaveSingleItem();
        issue.ShouldSatisfyAllConditions(
            () => issue.Title.ShouldBe("Original title"),
            () => dispatcher.DispatchedEvents.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheIssueExistsInAClosedState_ARepeatedIssueDetectedLeavesIt()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        _dbContext.Set<Issue>().Add(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).WithIssueNumber(42).Completed());
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        IIntegrationEventHandler<IssueDetected> sut = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);

        // Act
        await sut.HandleAsync(Detected(repositoryId, 42, "Detected again"), CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        _dbContext.Set<Issue>().ShouldHaveSingleItem().ShouldBeOfType<CompletedIssue>();
    }

    [Fact]
    public async Task WhenTheIssueWasAlreadyDetected_LogsAtInformation()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        IIntegrationEventHandler<IssueDetected> first = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);
        await first.HandleAsync(Detected(repositoryId, 42, "Title"), CancellationToken.None);
        CapturingLogger<CreateIssueHandler> logger = new();
        IIntegrationEventHandler<IssueDetected> sut = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, logger);

        // Act
        await sut.HandleAsync(Detected(repositoryId, 42, "Title"), CancellationToken.None);

        // Assert
        (LogLevel Level, string Message, Exception? _) entry = logger.Entries.ShouldHaveSingleItem();
        entry.ShouldSatisfyAllConditions(
            () => entry.Level.ShouldBe(LogLevel.Information),
            () => entry.Message.ShouldBe($"Issue #42 in repository {repositoryId} already exists; ignoring repeated IssueDetected."));
    }

    [Fact]
    public async Task WhenAnotherRepositoryHasTheSameIssueNumber_CreatesTheIssue()
    {
        // Arrange
        MonitoredRepositoryId otherRepositoryId = MonitoredRepositoryId.New();
        _dbContext.Set<Issue>().Add(new IssueBuilder().WithMonitoredRepositoryId(otherRepositoryId).WithIssueNumber(42).TriageQueued());
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        IIntegrationEventHandler<IssueDetected> sut = new CreateIssueHandler(_dbContext, new NullDomainEventDispatcher(), TimeProvider.System, NullLogger<CreateIssueHandler>.Instance);

        // Act
        await sut.HandleAsync(Detected(repositoryId, 42, "Same number elsewhere"), CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        _dbContext.Set<Issue>().Count(i => i.MonitoredRepositoryId == repositoryId).ShouldBe(1);
    }

    private static IssueDetected Detected(MonitoredRepositoryId repositoryId, int issueNumber, string title) =>
        new(
            MonitoredRepositoryId: repositoryId,
            IssueNumber: issueNumber,
            Title: title,
            Author: "octocat",
            Url: $"https://github.com/owner/repo/issues/{issueNumber}",
            Labels: ["foundry"],
            IssueKindLabel: null,
            DetectedAt: DateTimeOffset.UtcNow);
}
