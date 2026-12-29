using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.WorkerRunPublisherTests;

public sealed partial class PublishAsync
{
    [Fact]
    public async Task TheOpenedPullRequest_ShowsTheAnswerAndNamesTheUnansweredItem()
    {
        // Arrange
        SeedRunOwingDescriptionItems();
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["feat: add page"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        string body = _commands.Opened.ShouldHaveSingleItem().Body;
        body.ShouldSatisfyAllConditions(
            () => body.ShouldContain("> - Not recorded: The post-merge steps"),
            () => body.ShouldContain("**Required by the issue**\n\n**The commands run and their outcome**\n\nRan `make smoke`: passed."));
    }

    [Fact]
    public async Task TheSummaryCommentOnAnOpenPullRequest_ShowsTheAnswerAndNamesTheUnansweredItem()
    {
        // Arrange
        SeedRunOwingDescriptionItems();
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["feat: add page"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, OpenPullRequestUrl)));

        // Assert
        string comment = _commands.Summaries.ShouldHaveSingleItem().Body;
        comment.ShouldSatisfyAllConditions(
            () => comment.ShouldContain("> - Not recorded: The post-merge steps"),
            () => comment.ShouldContain("**The commands run and their outcome**\n\nRan `make smoke`: passed."));
    }

    private void SeedRunOwingDescriptionItems()
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(_issueId, WorkerRunId.New());
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        starting.RecordDescriptionItems(["The commands run and their outcome", "The post-merge steps"]);
        ActiveRun active = starting.Activate(ContainerId.From("container-1"), BranchName.From(Branch), _repositoryId);
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
            containerOutput: null,
            RunVerdict.Done([]),
            new RunPullRequestText("Add page", new RunPullRequestDescription(null, ["Adds the page."], ["dotnet test: passed."], [], null)
            {
                DescriptionItems = [new RunDescriptionItemAnswer("D1", "Ran `make smoke`: passed.")],
            }));
        db.Set<WorkerRun>().Add(publishing);
        db.SaveChanges();
    }
}
