using System.Net;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.Feedback;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitHubIssueProviderTests;

public sealed class WriteAccessRule
{
    private static readonly Uri ApiBaseUrl = new("https://api.github.com");
    private const string Token = "token";
    private const string PullRequestUrl = "https://github.com/owner/repo/pull/1";
    private const string RepositoryPath = "/repos/owner/repo";
    private const string CommentsPath = "/repos/owner/repo/issues/7/comments";
    private const string GraphQlPath = "/graphql";
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Since = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    // Response shapes from GitHub REST "Get a repository" and "Get repository permissions for a user".
    private const string PublicRepository = """{ "id": 1, "visibility": "public", "private": false }""";
    private const string InternalRepository = """{ "id": 1, "visibility": "internal", "private": true }""";
    private const string PrivateRepository = """{ "id": 1, "visibility": "private", "private": true }""";

    private static readonly RepositorySlug Slug = RepositorySlug.Create("owner/repo").ValueOrThrow();

    private static string Permission(string permission) =>
        $$"""{ "permission": "{{permission}}", "role_name": "{{permission}}", "user": { "login": "x" } }""";

    private static string PermissionPath(string login) => $"/repos/owner/repo/collaborators/{login}/permission";

    private static string IssueComment(long id, string login, string type = "User", string createdAt = "2026-06-01T10:00:00Z") =>
        $$"""{ "id": {{id}}, "body": "comment of {{login}}", "created_at": "{{createdAt}}", "user": { "login": "{{login}}", "type": "{{type}}" } }""";

    private static string Comments(params string[] comments) => $"[{string.Join(',', comments)}]";

    private static GitHubIssueProvider BuildSut(
        HttpMessageHandler handler,
        WriteAccessCommentFilter? filter = null)
    {
        HttpClient httpClient = new(handler);
        GitHubHttpClient gitHubHttpClient = new(
            httpClient,
            NullLogger<GitHubHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);
        return new GitHubIssueProvider(
            gitHubHttpClient,
            new GitHubJobLogClient(httpClient),
            new ActionableFeedbackPolicy(new FakeTimeProvider(Now)),
            filter ?? WriteAccessFilters.Create(),
            WriteAccessFilters.CreateTextAcceptance(),
            Token,
            ApiBaseUrl);
    }

    private static Task<Result<IReadOnlyList<ProviderComment>>> ReadIssueFeedbackAsync(
        GitHubIssueProvider sut,
        PostedCommentIds? posted = null) =>
        sut.GetIssueFeedbackAsync(Slug, 7, Since, posted ?? PostedCommentIds.None, CancellationToken.None);

    private static IReadOnlyList<string> PathsRead(MethodRoutedFakeHandler handler) =>
        [.. handler.Requests.Select(request => request.Path)];

    [Theory]
    [InlineData("admin", true)]
    [InlineData("write", true)]
    [InlineData("read", false)]
    [InlineData("none", false)]
    public async Task WhenTheRepositoryIsPublic_KeepsACommentOnlyWhenItsAuthorHasWriteAccess(string permission, bool kept)
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.OK, Permission(permission));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ValueOrThrow().Count.ShouldBe(kept ? 1 : 0);
    }

    [Fact]
    public async Task WhenTheRepositoryIsInternal_ExcludesACommentByAnAuthorWithoutWriteAccess()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, InternalRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenThePermissionLookupAnswersNotFound_ExcludesTheComment()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.NotFound, """{ "message": "Not Found" }""");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheRepositoryIsPrivate_KeepsEveryCommentWithoutAPermissionLookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice"), IssueComment(2, "bob")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PrivateRepository);
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().Select(c => c.AuthorLogin).ShouldBe(["alice", "bob"]),
            () => PathsRead(handler).ShouldBe([CommentsPath, RepositoryPath]));
    }

    [Fact]
    public async Task WhenACommentHasNoAuthor_ExcludesItWithoutALookup()
    {
        // Arrange
        const string deletedAccountComment =
            """[{ "id": 1, "body": "ghost", "created_at": "2026-06-01T10:00:00Z", "user": null }]""";
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, deletedAccountComment)
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository);
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeEmpty(),
            () => PathsRead(handler).ShouldBe([CommentsPath, RepositoryPath]));
    }

    [Fact]
    public async Task WhenIssueFeedbackHoldsABotComment_KeepsItWithoutALookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "ci[bot]", "Bot")));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().Single().AuthorIsBot.ShouldBeTrue(),
            () => PathsRead(handler).ShouldBe([CommentsPath]));
    }

    [Fact]
    public async Task WhenACommentIsInThePostedRegistry_ExcludesItBeforeAnyLookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "foundry-owner")));
        GitHubIssueProvider sut = BuildSut(handler);
        PostedCommentIds posted = new([PostedCommentKey.Conversation(ProviderCommentId.Create(1).ValueOrThrow())]);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut, posted);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeEmpty(),
            () => PathsRead(handler).ShouldBe([CommentsPath]));
    }

    [Fact]
    public async Task WhenEveryCommentIsOlderThanTheCutoff_ReadsNeitherVisibilityNorPermission()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice", createdAt: "2026-05-01T10:00:00Z")));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeEmpty(),
            () => PathsRead(handler).ShouldBe([CommentsPath]));
    }

    [Fact]
    public async Task WhenTheIssueIsReadForContent_KeepsABotCommentWithoutALookupAndExcludesAReader()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, "/repos/owner/repo/issues/7", HttpStatusCode.OK, """{ "number": 7, "title": "T", "body": "B" }""")
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "ci[bot]", "Bot"), IssueComment(2, "bob")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("bob"), HttpStatusCode.OK, Permission("read"))
            .Respond(HttpMethod.Post, GraphQlPath, HttpStatusCode.OK, """{ "data": { "repository": { "issue": { "author": { "__typename": "User", "login": "owner" }, "createdAt": "2026-05-01T10:00:00Z", "editor": null, "lastEditedAt": null, "timelineItems": { "nodes": [] } } } } }""")
            .Respond(HttpMethod.Get, PermissionPath("owner"), HttpStatusCode.OK, Permission("admin"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<ProviderIssueContent> result = await sut.GetIssueContentAsync(Slug, 7, CancellationToken.None);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().Comments.Select(c => c.AuthorLogin).ShouldBe(["ci[bot]"]),
            () => PathsRead(handler).ShouldNotContain(PermissionPath("ci[bot]")));
    }

    [Fact]
    public async Task WhenTheIssueIsReadForContentAndALookupFails_FailsTheWholeRead()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, "/repos/owner/repo/issues/7", HttpStatusCode.OK, """{ "number": 7, "title": "T", "body": "B" }""")
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(2, "bob")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.BadGateway, "{}");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<ProviderIssueContent> result = await sut.GetIssueContentAsync(Slug, 7, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<ProviderIssueContent>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task WhenThePermissionLookupFailsTransiently_FailsTheReadAsTransient(HttpStatusCode status)
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), status, "{}");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<IReadOnlyList<ProviderComment>>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }

    [Fact]
    public async Task WhenThePermissionLookupIsRateLimitedWithForbidden_FailsTheReadAsTransient()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.Forbidden, "{}");
        handler.ResponseHeaders["X-RateLimit-Remaining"] = "0";
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<IReadOnlyList<ProviderComment>>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task WhenThePermissionLookupFailsOtherwise_FailsTheReadAsUnknownNamingTheLookup(HttpStatusCode status)
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), status, "{}");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        Error error = result.ShouldBeOfType<Result<IReadOnlyList<ProviderComment>>.Failure>().Error;
        error.ShouldSatisfyAllConditions(
            () => error.Kind.ShouldBe(ErrorKind.Unknown),
            () => error.Message.ShouldStartWith("Reading a comment author's write access failed"));
    }

    [Fact]
    public async Task WhenTheVisibilityLookupFails_FailsTheReadAsUnknownNamingTheLookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.Forbidden, "{}");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        Error error = result.ShouldBeOfType<Result<IReadOnlyList<ProviderComment>>.Failure>().Error;
        error.ShouldSatisfyAllConditions(
            () => error.Kind.ShouldBe(ErrorKind.Unknown),
            () => error.Message.ShouldStartWith("Reading the repository's visibility failed"));
    }

    [Fact]
    public async Task WhenAReadFailedOnALookup_ALaterReadWhoseLookupSucceedsReturnsTheSameComment()
    {
        // Arrange
        WriteAccessCommentFilter filter = WriteAccessFilters.Create();
        MethodRoutedFakeHandler failing = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.ServiceUnavailable, "{}");
        MethodRoutedFakeHandler succeeding = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.OK, Permission("write"));
        Result<IReadOnlyList<ProviderComment>> first = await ReadIssueFeedbackAsync(BuildSut(failing, filter));

        // Act
        Result<IReadOnlyList<ProviderComment>> second = await ReadIssueFeedbackAsync(BuildSut(succeeding, filter));

        // Assert
        second.ShouldSatisfyAllConditions(
            () => first.IsSuccess.ShouldBeFalse(),
            () => second.ValueOrThrow().Single().Id.ShouldBe(ProviderCommentId.Create(1).ValueOrThrow()));
    }

    [Fact]
    public async Task WhenTwoReadsFollowEachOther_ReadsVisibilityAndAWriteAnswerOnce()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice"), IssueComment(2, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.OK, Permission("write"));
        GitHubIssueProvider sut = BuildSut(handler);
        await ReadIssueFeedbackAsync(sut);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().Count.ShouldBe(2),
            () => PathsRead(handler).Count(path => path == RepositoryPath).ShouldBe(1),
            () => PathsRead(handler).Count(path => path == PermissionPath("alice")).ShouldBe(1));
    }

    [Fact]
    public async Task WhenTheSameAuthorCommentsOnAnotherRepository_LooksTheAuthorUpAgain()
    {
        // Arrange
        RepositorySlug other = RepositorySlug.Create("owner/other").ValueOrThrow();
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "alice")))
            .Respond(HttpMethod.Get, "/repos/owner/other/issues/7/comments", HttpStatusCode.OK, Comments(IssueComment(2, "alice")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, "/repos/owner/other", HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.OK, Permission("write"))
            .Respond(HttpMethod.Get, "/repos/owner/other/collaborators/alice/permission", HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler);
        await ReadIssueFeedbackAsync(sut);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await sut.GetIssueFeedbackAsync(
            other, 7, Since, PostedCommentIds.None, CancellationToken.None);

        // Assert
        result.ValueOrThrow().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenCommentsAreExcluded_LogsTheRepositoryIssueAndCountWithoutTheLogin()
    {
        // Arrange
        RecordingLogger<WriteAccessCommentFilter> logger = new();
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, CommentsPath, HttpStatusCode.OK, Comments(IssueComment(1, "mallory"), IssueComment(2, "mallory")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("mallory"), HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler, WriteAccessFilters.Create(logger));

        // Act
        await ReadIssueFeedbackAsync(sut);

        // Assert
        (LogLevel level, string message) = logger.Entries.ShouldHaveSingleItem();
        message.ShouldSatisfyAllConditions(
            () => level.ShouldBe(LogLevel.Information),
            () => message.ShouldContain("owner/repo"),
            () => message.ShouldContain("issue #7"),
            () => message.ShouldContain("2"),
            () => message.ShouldNotContain("mallory"),
            () => message.ShouldNotContain("comment of"));
    }

    private static string ReviewGraphQl(params (long Id, string Login, string CreatedAt)[] comments) =>
        $$"""
        {
          "data": {
            "rateLimit": { "cost": 1, "remaining": 4990, "limit": 5000, "resetAt": "2026-11-27T10:23:06Z" },
            "repository": {
              "pullRequest": {
                "comments": {
                  "nodes": [{{string.Join(',', comments.Select(c =>
                      $$"""{ "databaseId": {{c.Id}}, "body": "comment of {{c.Login}}", "createdAt": "{{c.CreatedAt}}", "author": { "login": "{{c.Login}}", "__typename": "User" } }"""))}}]
                },
                "reviewThreads": { "nodes": [] },
                "reviews": { "nodes": [] }
              }
            }
          }
        }
        """;

    [Fact]
    public async Task WhenAnExcludedReviewCommentIsInsideTheQuietPeriod_ItHoldsNothingBackAndMovesNoCutoff()
    {
        // Arrange
        string json = ReviewGraphQl(
            (1, "alice", "2026-08-01T10:00:00Z"),
            (2, "mallory", "2026-08-02T10:00:00Z"),
            (3, "mallory", "2026-09-01T11:59:30Z"));
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Post, GraphQlPath, HttpStatusCode.OK, json)
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.OK, Permission("write"))
            .Respond(HttpMethod.Get, PermissionPath("mallory"), HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<ReviewFeedback> result = await sut.GetReviewFeedbackAsync(
            Slug, PullRequestUrl, Since, PostedCommentIds.None, CancellationToken.None);

        // Assert
        ReviewFeedback feedback = result.ValueOrThrow();
        feedback.ShouldSatisfyAllConditions(
            () => feedback.Comments.Select(c => c.Body).ShouldBe(["comment of alice"]),
            () => feedback.HeldBackUntil.ShouldBeNull(),
            () => feedback.OmittedCommentCount.ShouldBe(0),
            () => feedback.NewestCommentAt.ShouldBe(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task WhenAReviewLookupFails_FailsTheReadSoTheCutoffStays()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Post, GraphQlPath, HttpStatusCode.OK, ReviewGraphQl((1, "alice", "2026-08-01T10:00:00Z")))
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.InternalServerError, "{}");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<ReviewFeedback> result = await sut.GetReviewFeedbackAsync(
            Slug, PullRequestUrl, Since, PostedCommentIds.None, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<ReviewFeedback>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
