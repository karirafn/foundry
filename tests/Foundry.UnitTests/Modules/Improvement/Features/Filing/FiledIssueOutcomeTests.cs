using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Filing;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.UnitTests.Modules.Improvement.Features.Retrospectives;
using Foundry.UnitTests.Modules.Improvement.Features.Suggestions;
using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Filing;

/// <summary>The filing results Monitoring reports, and the closures that move a filed suggestion to closed-unmerged.</summary>
public sealed class FiledIssueOutcomeTests : RetrospectiveDatabase
{
    private const int IssueNumber = 31;
    private const string IssueUrl = "https://github.com/owner/repo/issues/31";

    private const string PullRequestUrl = "https://github.com/owner/repo/pull/32";

    private static readonly MonitoredRepositoryId Repository = MonitoredRepositoryId.New();

    private static readonly DateTimeOffset FinishedAt = OpenedAt.AddDays(2);

    private static readonly CommitSha MergeCommit = CommitSha.From("ca8061f07b5114e99b114023e6bf6e0b97a5ad06");

    private readonly StubCommitAncestryQueries _ancestry = new();

    private readonly RecordingSuggestionBroadcaster _broadcaster = new();

    [Theory]
    [InlineData(true, "filed")]
    [InlineData(false, "filed_without_trigger_label")]
    public async Task WhenTheIssueIsFiled_TheSuggestionMovesToIssueCreatedWithTheIssue(bool triggerLabelApplied, string status)
    {
        // Arrange
        Suggestion suggestion = await StoreRequestedAsync();

        // Act
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            SuggestionIssueFiledHandler sut = new(dbContext, _broadcaster.UpdatesFor(dbContext), new FixedTimeProvider(OpenedAt), NullLogger<SuggestionIssueFiledHandler>.Instance);
            await sut.HandleAsync(new SuggestionIssueFiled(suggestion.Id.Value, IssueNumber, IssueUrl, triggerLabelApplied), Ct);
        }

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        IssueFilingResponse response = GetIssueFiling.Describe(stored).ShouldNotBeNull();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.IssueCreated),
            () => response.Status.ShouldBe(status),
            () => response.IssueNumber.ShouldBe(IssueNumber),
            () => response.IssueUrl.ShouldBe(IssueUrl),
            () => response.Message.ShouldBe(triggerLabelApplied ? null : "Add the foundry label to the issue so Foundry picks it up"));
    }

    [Fact]
    public async Task WhenFilingFails_TheSuggestionStaysOpenWithTheReason()
    {
        // Arrange
        Suggestion suggestion = await StoreRequestedAsync();

        // Act
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            await new SuggestionIssueFilingFailedHandler(dbContext, _broadcaster.UpdatesFor(dbContext))
                .HandleAsync(new SuggestionIssueFilingFailed(suggestion.Id.Value, "returned 403."), Ct);
        }

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        IssueFilingResponse response = GetIssueFiling.Describe(stored).ShouldNotBeNull();
        (stored.State, response.Status, response.Reason).ShouldBe((SuggestionState.Open, "failed", "returned 403."));
    }

    [Fact]
    public async Task WhenTheFiledIssueCompletesWithoutAMerge_TheSuggestionIsClosedUnmerged()
    {
        // Arrange
        await StoreFiledAsync();

        // Act
        await FinishAsync(IssueFinished.CompletedOutcome, pullRequestMerged: false);

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.State.ShouldBe(SuggestionState.ClosedUnmerged);
        stored.StateHistory[^1].Reason.ShouldBe("issue closed");
    }

    [Fact]
    public async Task WhenTheFiledIssueFailed_TheSuggestionStaysIssueCreated()
    {
        // Arrange
        await StoreFiledAsync();

        // Act
        await FinishAsync(IssueFinished.FailedOutcome, pullRequestMerged: false);

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().State.ShouldBe(SuggestionState.IssueCreated);
    }

    [Fact]
    public async Task WhenTheFiledIssueCompletesMerged_TheSuggestionMovesToMergedWithTheMergeTime()
    {
        // Arrange
        await StoreFiledAsync();

        // Act
        await FinishAsync(IssueFinished.CompletedOutcome, pullRequestMerged: true);

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Merged),
            () => stored.MergedAt.ShouldBe(FinishedAt),
            () => stored.MergedPullRequestUrl.ShouldBe(PullRequestUrl),
            () => stored.StateHistory[^1].ChangedAt.ShouldBe(FinishedAt));
    }

    [Fact]
    public async Task WhenAFoundrySuggestionMerges_ReadsAndKeepsTheMergeCommitFromTheFilingRepository()
    {
        // Arrange
        await StoreFiledAsync();
        _ancestry.MergeCommit = Result<MergeCommitLookup>.Ok(new MergeCommitLookup.Landed(MergeCommit));

        // Act
        await FinishAsync(IssueFinished.CompletedOutcome, pullRequestMerged: true);

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().MergeCommit.ShouldBe(MergeCommit);
        _ancestry.MergeCommitReads.ShouldBe([(Repository, PullRequestUrl)]);
    }

    [Fact]
    public async Task WhenTheMergeCommitReadFails_TheSuggestionStillMergesWithoutIt()
    {
        // Arrange
        await StoreFiledAsync();
        _ancestry.MergeCommit = Result<MergeCommitLookup>.Fail(new Error("Provider.Transient", "unavailable"));

        // Act
        await FinishAsync(IssueFinished.CompletedOutcome, pullRequestMerged: true);

        // Assert
        Suggestion stored = (await ReadSuggestionsAsync()).ShouldHaveSingleItem();
        (stored.State, stored.MergeCommit).ShouldBe((SuggestionState.Merged, null));
    }

    [Fact]
    public async Task WhenTheFiledIssueIsUntracked_TheSuggestionIsClosedUnmerged()
    {
        // Arrange
        await StoreFiledAsync();

        // Act
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            await new FiledIssueUntrackedHandler(dbContext, _broadcaster.UpdatesFor(dbContext), new FixedTimeProvider(OpenedAt.AddDays(2)))
                .HandleAsync(new ProviderIssueUntracked(Repository, IssueNumber), Ct);
        }

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().State.ShouldBe(SuggestionState.ClosedUnmerged);
    }

    [Fact]
    public async Task WhenAnotherRepositorysIssueWithTheSameNumberIsUntracked_ChangesNothing()
    {
        // Arrange
        await StoreFiledAsync();

        // Act
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            await new FiledIssueUntrackedHandler(dbContext, _broadcaster.UpdatesFor(dbContext), new FixedTimeProvider(OpenedAt.AddDays(2)))
                .HandleAsync(new ProviderIssueUntracked(MonitoredRepositoryId.New(), IssueNumber), Ct);
        }

        // Assert
        (await ReadSuggestionsAsync()).ShouldHaveSingleItem().State.ShouldBe(SuggestionState.IssueCreated);
    }

    private async Task FinishAsync(string outcome, bool pullRequestMerged)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        FiledIssueFinishedHandler sut = new(dbContext, _broadcaster.UpdatesFor(dbContext), new StubFinishedIssueQueries(), _ancestry, new FixedTimeProvider(FinishedAt));
        await sut.HandleAsync(new IssueFinished(Guid.NewGuid(), outcome, Guid.NewGuid(), pullRequestMerged), Ct);
    }

    private async Task<Suggestion> StoreRequestedAsync()
    {
        Suggestion suggestion = RaiseOpen(Entry("e1"), at: OpenedAt.AddDays(-1));
        IssueText text = IssueText.Create("Title", "Body").ShouldBeOfType<Result<IssueText>.Success>().Value;
        suggestion.RequestIssue(text, Repository, OpenedAt.AddHours(-1)).IsSuccess.ShouldBeTrue();
        suggestion.ClearIntegrationEvents();
        await StoreAsync(suggestion);
        return suggestion;
    }

    private async Task StoreFiledAsync()
    {
        Suggestion suggestion = await StoreRequestedAsync();
        await using FoundryDbContext dbContext = CreateDbContext();
        await new SuggestionIssueFiledHandler(dbContext, _broadcaster.UpdatesFor(dbContext), new FixedTimeProvider(OpenedAt), NullLogger<SuggestionIssueFiledHandler>.Instance)
            .HandleAsync(new SuggestionIssueFiled(suggestion.Id.Value, IssueNumber, IssueUrl, TriggerLabelApplied: true), Ct);
    }

    private sealed class StubFinishedIssueQueries : IFinishedIssueQueries
    {
        public Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken) =>
            Task.FromResult<FinishedIssueDispatch?>(new FinishedIssueDispatch(
                issueId,
                IssueNumber,
                "Title",
                "owner/repo",
                new Uri("https://example.test/owner/repo.git"),
                Repository,
                new WorkerProvider.GitHub(),
                "https://example.test/api/issues/31",
                [],
                [],
                false,
                PullRequestUrl));
    }
}
