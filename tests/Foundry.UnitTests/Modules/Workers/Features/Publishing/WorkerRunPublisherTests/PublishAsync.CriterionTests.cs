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
    public async Task TheOpenedPullRequest_ShowsTheStoredCriterionTests()
    {
        // Arrange
        SeedRunWithCriterionTests();
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 1, ["feat: add page"], [], []));

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true));

        // Assert
        _commands.Opened.ShouldHaveSingleItem().Body.ShouldContain(
            "<details><summary>Tests by criterion (2)</summary>\n\n"
            + "- AC1: `Retries_BackOff` in `tests/RetryTests.cs`\n"
            + "- AC2: no test — A person checks the dashboard.\n\n</details>");
    }

    private void SeedRunWithCriterionTests()
    {
        using FoundryDbContext db = CreateDbContext();
        StartingRun starting = StartingRun.Begin(_issueId, WorkerRunId.New());
        starting.RecordPreparedBase(Base, MonitoredRepositoryId.New());
        ActiveRun active = starting.Activate(ContainerId.From("container-1"), BranchName.From(Branch), _repositoryId);
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow),
            containerOutput: null,
            RunVerdict.Done([]),
            new RunPullRequestText("Add page", new RunPullRequestDescription(null, ["Adds the page."], ["dotnet test: passed."], [], null)
            {
                CriterionTests =
                [
                    new RunCriterionTests("AC2", [], "A person checks the dashboard."),
                    new RunCriterionTests("AC1", [new RunCriterionTest("tests/RetryTests.cs", "Retries_BackOff")], null),
                ],
            }));
        db.Set<WorkerRun>().Add(publishing);
        db.SaveChanges();
    }
}
