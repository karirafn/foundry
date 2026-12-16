using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Docker;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

public sealed partial class HandleAsync
{
    private const string IssueImage = "https://github.com/user-attachments/assets/5e1f";
    private static readonly byte[] IssueImagePng = [0x89, 0x50, 0x4E, 0x47];
    private static readonly ReviewComment ImageReviewComment = new($"The header overlaps: ![shot]({IssueImage})");

    private static IssueClaimed ImageRevisionEvent() =>
        BuildEvent(
            branchName: "feat/42-fix",
            context: new DispatchContext.Revision(
                "feat/42-fix",
                "https://github.com/owner/repo/pull/10",
                new RevisionTrigger.ReviewFeedback([ImageReviewComment], 0, null)));

    private async Task<WorkerContainerSpec> StartRevisionAsync(StubIssueImageQueries images)
    {
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        await BuildHandler(orchestrator: orchestrator, reviewImageQueries: images)
            .HandleAsync(ImageRevisionEvent(), TestContext.Current.CancellationToken);
        return orchestrator.LastSpec.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenARevisionCommentHasAnUploadedImage_TheImageFileIsInTheRunsWorkspace()
    {
        // Arrange
        StubIssueImageQueries images = new StubIssueImageQueries().WithImage(IssueImage, IssueImageFormat.Png, IssueImagePng);

        // Act
        WorkerContainerSpec spec = await StartRevisionAsync(images);

        // Assert
        ContainerFile.Bytes file = spec.Files.OfType<ContainerFile.Bytes>().ShouldHaveSingleItem();
        file.ShouldSatisfyAllConditions(
            () => file.Path.ShouldBe("/handoff/in/images/1.png"),
            () => file.Content.ToArray().ShouldBe(IssueImagePng));
    }

    [Fact]
    public async Task WhenARevisionCommentHasAnUploadedImage_ThePromptNamesItsLocalPathBesideTheComment()
    {
        // Arrange
        StubIssueImageQueries images = new StubIssueImageQueries().WithImage(IssueImage, IssueImageFormat.Png, IssueImagePng);

        // Act
        WorkerContainerSpec spec = await StartRevisionAsync(images);

        // Assert
        spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
            $"- The header overlaps: ![shot]({IssueImage})\n  Image: /handoff/in/images/1.png (from {IssueImage})");
    }

    [Fact]
    public async Task WhenTheImageDownloadFails_ThePromptSaysItCouldNotBeFetchedAndTheRunStarts()
    {
        // Arrange
        StubIssueImageQueries images = new StubIssueImageQueries().WithFailedImage(IssueImage, "no answer within 30 seconds");

        // Act
        WorkerContainerSpec spec = await StartRevisionAsync(images);

        // Assert
        spec.ShouldSatisfyAllConditions(
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
                $"Image {IssueImage} could not be fetched: no answer within 30 seconds"),
            () => spec.Files.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheRepositoryCannotBeRead_ThePromptSaysEachImageCouldNotBeFetched()
    {
        // Arrange
        StubIssueImageQueries images = new StubIssueImageQueries()
            .WithFailure(new Error("PostExitProviderQueries.CredentialNotFound", "No credential covers the repository."));

        // Act
        WorkerContainerSpec spec = await StartRevisionAsync(images);

        // Assert
        spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
            $"Image {IssueImage} could not be fetched: No credential covers the repository.");
    }

    [Fact]
    public async Task WhenARevisionCommentHasNoImage_NoDownloadIsRequested()
    {
        // Arrange
        StubIssueImageQueries images = new();
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        IssueClaimed @event = BuildEvent(
            branchName: "feat/42-fix",
            context: new DispatchContext.Revision(
                "feat/42-fix",
                "https://github.com/owner/repo/pull/10",
                new RevisionTrigger.ReviewFeedback([new ReviewComment("Rename it.")], 0, null)));

        // Act
        await BuildHandler(orchestrator: orchestrator, reviewImageQueries: images)
            .HandleAsync(@event, TestContext.Current.CancellationToken);

        // Assert
        images.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAReviewFollowsARevisionOfAnImageComment_TheReviewGetsTheImageInItsReviewDirectory()
    {
        // Arrange
        StubIssueImageQueries images = new StubIssueImageQueries().WithImage(IssueImage, IssueImageFormat.Png, IssueImagePng);
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildReviewHandler(orchestrator: orchestrator, reviewImageQueries: images);
        IssueClaimed review = BuildReviewEvent();
        IssueClaimed withLog = review with
        {
            Dispatch = review.Dispatch with
            {
                Clarifications = [Clarification.Request([ImageReviewComment], 0, DateTimeOffset.UtcNow)],
            },
        };

        // Act
        await sut.HandleAsync(withLog, TestContext.Current.CancellationToken);

        // Assert
        WorkerContainerSpec spec = orchestrator.LastSpec.ShouldNotBeNull();
        spec.ShouldSatisfyAllConditions(
            () => spec.Files.OfType<ContainerFile.Bytes>().ShouldHaveSingleItem().Path.ShouldBe("/handoff/in/review/images/1.png"),
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
                $"Image: /handoff/in/review/images/1.png (from {IssueImage})"));
    }

    private static StubIssueContentQueries ContentWith(string body, params IssueContentComment[] comments) =>
        new(Result<IssueContent>.Ok(new IssueContent("Fix layout", body, comments, SpecHashFixtures.Any)));

    private static string Upload(string name) => $"https://github.com/user-attachments/assets/{name}";

    private static string Markdown(string name) => $"![{name}]({Upload(name)})";

    private static StubIssueImageQueries FetchesBodyImage() =>
        new StubIssueImageQueries().WithImage(IssueImage, IssueImageFormat.Png, IssueImagePng);

    private static readonly StubIssueContentQueries BodyWithImage = ContentWith($"It overflows: ![shot]({IssueImage})");

    private static void ShouldHoldTheBodyImageIn(WorkerContainerSpec spec, string directory) =>
        spec.ShouldSatisfyAllConditions(
            () => spec.Files.OfType<ContainerFile.Bytes>().ShouldHaveSingleItem().Path.ShouldBe($"{directory}/1.png"),
            () => spec.EnvironmentVariables["SYSTEM_PROMPT"].ShouldContain(
                $"It overflows: ![shot]({IssueImage})\nImage: {directory}/1.png (from {IssueImage})\n</issue-body>"));

    [Fact]
    public async Task WhenAFreshRunsIssueBodyHasAnUploadedImage_TheImageIsInTheRunsWorkspaceAndNamedInTheBody()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);

        // Act
        await BuildHandler(orchestrator: orchestrator, issueContentQueries: BodyWithImage, reviewImageQueries: FetchesBodyImage())
            .HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        ShouldHoldTheBodyImageIn(orchestrator.LastSpec.ShouldNotBeNull(), "/handoff/in/images");
    }

    [Fact]
    public async Task WhenATriageRunsIssueBodyHasAnUploadedImage_TheImageIsInTheImagesDirectory()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: new StubWorkerRoleCatalogStore(CatalogWithRestricted(WorkerRole.Triage)),
            issueContentQueries: BodyWithImage,
            reviewImageQueries: FetchesBodyImage());

        // Act
        await sut.HandleAsync(
            BuildEvent(context: new DispatchContext.Triage(), withoutBranch: true),
            TestContext.Current.CancellationToken);

        // Assert
        ShouldHoldTheBodyImageIn(orchestrator.LastSpec.ShouldNotBeNull(), "/handoff/in/images");
    }

    [Fact]
    public async Task WhenAPostmortemsIssueBodyHasAnUploadedImage_TheImageIsInTheImagesDirectory()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildHandler(
            orchestrator: orchestrator,
            roleCatalog: PostmortemCatalog(),
            issueContentQueries: BodyWithImage,
            reviewImageQueries: FetchesBodyImage());

        // Act
        await sut.StartPostmortemAsync(FinishedIssue(), TestContext.Current.CancellationToken);

        // Assert
        ShouldHoldTheBodyImageIn(orchestrator.LastSpec.ShouldNotBeNull(), "/handoff/in/images");
    }

    [Fact]
    public async Task WhenAReviewRunsIssueBodyHasAnUploadedImage_TheImageIsInTheReviewImagesDirectory()
    {
        // Arrange
        StubWorkerOrchestrator orchestrator = new(succeeds: true);
        ClaimedRunPipeline sut = BuildReviewHandler(
            orchestrator: orchestrator,
            issueBody: $"It overflows: ![shot]({IssueImage})",
            reviewImageQueries: FetchesBodyImage());

        // Act
        await sut.HandleAsync(BuildReviewEvent(), TestContext.Current.CancellationToken);

        // Assert
        ShouldHoldTheBodyImageIn(orchestrator.LastSpec.ShouldNotBeNull(), "/handoff/in/review/images");
    }

    [Fact]
    public async Task WhenUploadsSitInEverySource_TheyAreRequestedOnceEachInTheIssuesOrder()
    {
        // Arrange
        StubIssueImageQueries images = new();
        StubIssueContentQueries content = ContentWith(
            $"Body {Markdown("body")} and {Markdown("feedback")}",
            new IssueContentComment(1, "bob", Markdown("older-comment"), DateTimeOffset.UnixEpoch),
            new IssueContentComment(2, "bob", Markdown("newer-comment"), DateTimeOffset.UnixEpoch.AddHours(1)));
        TrackerContext tracker = new(
            [
                new ReferencedIssue(5, IssueRelation.Mention, "First", true, [], ClosingMergeRequestState.None, Markdown("first-referenced")),
                new ReferencedIssue(6, IssueRelation.Mention, "Second", true, [], ClosingMergeRequestState.None, Markdown("second-referenced")),
            ],
            [],
            false,
            []);
        Clarification olderRound = Clarification
            .Ask([new InputQuestion.Legacy("Which?", "Two.", null)], DateTimeOffset.UnixEpoch, WorkerRunId.New())
            .Answer(ClarificationInput.FromComments(Markdown("older-answer")), DateTimeOffset.UnixEpoch.AddHours(1));
        Clarification newerRound = Clarification.Request(
            [new ReviewComment(Markdown("newer-requested"))],
            0,
            DateTimeOffset.UnixEpoch.AddHours(2));
        IssueClaimed claimed = ImageRevisionEvent();
        IssueClaimed revision = claimed with
        {
            Dispatch = claimed.Dispatch with
            {
                Context = new DispatchContext.Revision(
                    "feat/42-fix",
                    "https://github.com/owner/repo/pull/10",
                    new RevisionTrigger.ReviewFeedback([new ReviewComment(Markdown("feedback"))], 0, null)),
                Clarifications = [olderRound, newerRound],
            },
        };

        // Act
        await BuildHandler(
                issueContentQueries: content,
                trackerContextQueries: new StubTrackerContextQueries(tracker),
                reviewImageQueries: images)
            .HandleAsync(revision, TestContext.Current.CancellationToken);

        // Assert
        images.Requests.ShouldHaveSingleItem().ShouldBe(
        [
            Upload("feedback"),
            Upload("body"),
            Upload("newer-requested"),
            Upload("older-answer"),
            Upload("newer-comment"),
            Upload("older-comment"),
            Upload("first-referenced"),
            Upload("second-referenced"),
        ]);
    }

    [Fact]
    public async Task WhenAReviewRunsLogHasSeveralRequestedRounds_TheNewestRoundsUploadsAreRequestedFirst()
    {
        // Arrange
        StubIssueImageQueries images = new();
        IssueClaimed review = BuildReviewEvent();
        IssueClaimed withLog = review with
        {
            Dispatch = review.Dispatch with
            {
                Clarifications =
                [
                    Clarification.Request([new ReviewComment(Markdown("older"))], 0, DateTimeOffset.UnixEpoch),
                    Clarification.Request([new ReviewComment(Markdown("newer"))], 0, DateTimeOffset.UnixEpoch.AddHours(1)),
                ],
            },
        };

        // Act
        await BuildReviewHandler(reviewImageQueries: images).HandleAsync(withLog, TestContext.Current.CancellationToken);

        // Assert
        images.Requests.ShouldHaveSingleItem().ShouldBe([Upload("newer"), Upload("older")]);
    }

    [Fact]
    public async Task WhenAReferencedIssueBodyLinksAnUploadPastItsCap_TheUploadIsNotRequested()
    {
        // Arrange
        StubIssueImageQueries images = new();
        string body = new string('r', 16 * 1024) + Markdown("past-cap");
        TrackerContext tracker = new(
            [new ReferencedIssue(5, IssueRelation.Mention, "Long", true, [], ClosingMergeRequestState.None, body)],
            [],
            false,
            []);

        // Act
        await BuildHandler(trackerContextQueries: new StubTrackerContextQueries(tracker), reviewImageQueries: images)
            .HandleAsync(BuildEvent(), TestContext.Current.CancellationToken);

        // Assert
        images.Requests.ShouldBeEmpty();
    }
}
