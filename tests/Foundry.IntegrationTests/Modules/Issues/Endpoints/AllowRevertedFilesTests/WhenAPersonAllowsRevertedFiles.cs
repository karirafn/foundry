using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.AllowRevertedFilesTests;

// Posts through the real endpoint, then delivers the outbox row through the real relay, so the Workers handler resolves
// the files from the issue's stored run record and records the pending restore.
public sealed class WhenAPersonAllowsRevertedFiles : IAsyncDisposable
{
    private const int IssueNumber = 503;
    private const string VerifiedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
    private const string FontPath = "src/wwwroot/fonts/Archivo latin.woff2";
    private const string FontBlob = "5555555555555555555555555555555555555555";
    private const string PullRequest = "https://github.com/owner/repo/pull/507";
    private static readonly string FontSha256 = new('a', 64);
    private static readonly CommitSha RunCommit = CommitSha.From("3333333333333333333333333333333333333333");

    private static readonly string[] FontPaths = [FontPath];
    private static readonly string[] OtherPaths = ["docs/other.png"];

    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenAPersonAllowsRevertedFiles()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private IssueBuilder Builder() =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(_repositoryId)
            .WithIssueNumber(IssueNumber)
            .WithVerifiedHeadSha(VerifiedHead)
            .WithGateRevertedPaths([FontPath]);

    private async Task<TIssue> SeedAsync<TIssue>(TIssue issue, bool withRunRecord = true)
        where TIssue : Issue
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        dbContext.Set<Issue>().Add(issue);
        if (withRunRecord)
        {
            dbContext.Set<WorkerRun>().Add(RunRevertingFont(issue.Id));
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return issue;
    }

    private CompletedRun RunRevertingFont(IssueId issueId)
    {
        RevertedFile font = new(
            FontPath,
            RevertedFileReason.Binary,
            88_120,
            new RevertedFileIdentity(FontBlob, FontSha256, "100644", restoredBlobId: null, RunCommit));
        BranchName branch = BranchName.From("feat/503-add-font");
        DateTimeOffset exitedAt = DateTimeOffset.UtcNow.AddMinutes(-30);
        StartingRun starting = StartingRun.Begin(issueId, WorkerRunId.New());
        starting.RecordPreparedBase(new RunBase(CommitSha.From(VerifiedHead), null), _repositoryId);
        ActiveRun active = starting.Activate(ContainerId.From("container-allow"), branch, _repositoryId);
        PublishingRun publishing = active.BeginPublishing(
            new RunExit(0, OomKilled: false, RunStopReason.Exited, exitedAt),
            containerOutput: "log tail",
            RunVerdict.Done([]),
            new RunPullRequestText("Add font", new RunPullRequestDescription(null, ["Body"], ["dotnet test: passed."], [], null)));
        publishing.RecordPublished(new PublishResult.Published(RunCommit, 1, ["feat: add font"], [font], []), exitedAt);
        return publishing.Complete(0, branch, PullRequestUrl.From(PullRequest));
    }

    private Task<HttpResponseMessage> PostAsync(IssueId id, Body body) =>
        _client.PostAsJsonAsync(
            new Uri($"/api/issues/{id.Value}/allow-reverted-files", UriKind.Relative),
            body,
            TestContext.Current.CancellationToken);

    private async Task<List<PendingRestore>> RestoresAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DbContext>().Set<PendingRestore>()
            .AsNoTracking()
            .Where(p => p.RepositoryId == _repositoryId)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnOfferedPathOnTheVerifiedHead_IsAcceptedAndWorkersRecordsAPendingRestoreOfTheRecordedBytes()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());

        // Act
        HttpResponseMessage response = await PostAsync(review.Id, new Body(FontPaths, VerifiedHead));
        await _factory.Services.GetRequiredService<OutboxRelayService>().TickForTest(TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        PendingRestore restore = (await RestoresAsync()).ShouldHaveSingleItem();
        restore.ShouldSatisfyAllConditions(
            () => restore.Status.ShouldBe(PendingRestoreStatus.Pending),
            () => restore.IssueNumber.ShouldBe(IssueNumber),
            () => restore.Branch.ShouldBe(BranchName.From(review.BranchName)),
            () => restore.ExpectedHead.ShouldBe(CommitSha.From(VerifiedHead)),
            () => restore.Files.ShouldBe([new RevertedFileRestoreFile(FontPath, FontBlob, FontSha256, "100644", restoredBlobId: null)]));
    }

    [Fact]
    public async Task TheDetailOfAReviewIssue_ServesTheOfferAndThenThePendingRestore()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());

        // Act
        IssueDetail? before = await _client.GetFromJsonAsync<IssueDetail>(
            new Uri($"/api/issues/{review.Id.Value}", UriKind.Relative),
            TestContext.Current.CancellationToken);
        await PostAsync(review.Id, new Body(FontPaths, VerifiedHead));
        await _factory.Services.GetRequiredService<OutboxRelayService>().TickForTest(TestContext.Current.CancellationToken);
        IssueDetail? after = await _client.GetFromJsonAsync<IssueDetail>(
            new Uri($"/api/issues/{review.Id.Value}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        before.ShouldNotBeNull().ShouldSatisfyAllConditions(
            d => d.RevertedFileOffers.ShouldHaveSingleItem().ShouldBe(new RevertedFileOfferDetails(
                FontPath,
                "binary",
                88_120,
                FontSha256,
                $"https://github.com/owner/repo/blob/{RunCommit.Value}/src/wwwroot/fonts/Archivo%20latin.woff2")),
            d => d.RevertedFileRestore.ShouldBeNull(),
            d => d.StateDetails.ShouldNotBeNull().VerifiedHeadSha.ShouldBe(VerifiedHead));
        after.ShouldNotBeNull().RevertedFileRestore.ShouldBeOfType<RevertedFileRestoreDetails.Pending>().Files.ShouldBe(1);
    }

    [Fact]
    public async Task AnUnknownIssue_IsNotFound()
    {
        // Act
        HttpResponseMessage response = await PostAsync(IssueId.New(), new Body(FontPaths, VerifiedHead));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task EmptyPaths_AreABadRequest()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());

        // Act
        HttpResponseMessage response = await PostAsync(review.Id, new Body([], VerifiedHead));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AMissingHeadSha_IsABadRequest()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());

        // Act
        HttpResponseMessage response = await PostAsync(review.Id, new Body(FontPaths, HeadSha: null));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task APathTheIssueDoesNotOffer_IsABadRequest()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());

        // Act
        HttpResponseMessage response = await PostAsync(review.Id, new Body(OtherPaths, VerifiedHead));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AnIssueNotInReview_IsAConflict()
    {
        // Arrange
        ChecksPendingIssue checksPending = await SeedAsync(Builder().ChecksPending());

        // Act
        HttpResponseMessage response = await PostAsync(checksPending.Id, new Body(FontPaths, VerifiedHead));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AHeadThatIsNotTheVerifiedHead_IsAConflict()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());

        // Act
        HttpResponseMessage response = await PostAsync(review.Id, new Body(FontPaths, new string('9', 40)));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task ARequestWhileARestoreIsPending_IsAConflict()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());
        await PostAsync(review.Id, new Body(FontPaths, VerifiedHead));
        await _factory.Services.GetRequiredService<OutboxRelayService>().TickForTest(TestContext.Current.CancellationToken);

        // Act
        HttpResponseMessage response = await PostAsync(review.Id, new Body(FontPaths, VerifiedHead));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    private sealed record Body(string[] Paths, string? HeadSha);
}
