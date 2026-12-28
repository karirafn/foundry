using System.Net;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Infrastructure;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Modules.Monitoring.Infrastructure.RateBudget;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Features.Providers.Feedback;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabIssueProviderTests;

public sealed class WriteAccessRule
{
    private static readonly Uri ApiBaseUrl = new("https://gitlab.com/api/v4");
    private const string Token = "token";
    private const string MergeRequestUrl = "https://gitlab.com/group/project/-/merge_requests/1";
    private const string ProjectPath = "/api/v4/projects/group%2Fproject";
    private const string IssuePath = ProjectPath + "/issues/7";
    private const string NotesPath = ProjectPath + "/issues/7/notes";
    private const string DiscussionsPath = ProjectPath + "/merge_requests/1/discussions";
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Since = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    // Response shapes from GitLab "Projects API" GET /projects/:id and "Project members API" GET /projects/:id/members/all/:user_id.
    private const string PublicProject = """{ "id": 5, "visibility": "public" }""";
    private const string InternalProject = """{ "id": 5, "visibility": "internal" }""";
    private const string PrivateProject = """{ "id": 5, "visibility": "private" }""";

    private static readonly RepositorySlug Slug = RepositorySlug.Create("group/project").ValueOrThrow();

    private static string Member(int accessLevel) =>
        $$"""{ "id": 1, "username": "x", "state": "active", "access_level": {{accessLevel}} }""";

    private static string MemberPath(long userId) => $"{ProjectPath}/members/all/{userId}";

    private static string Note(long id, long userId, string username, bool system = false) =>
        $$"""{ "id": {{id}}, "body": "note of {{username}}", "system": {{(system ? "true" : "false")}}, "created_at": "2026-06-01T10:00:00Z", "author": { "id": {{userId}}, "username": "{{username}}" } }""";

    private static string Notes(params string[] notes) => $"[{string.Join(',', notes)}]";

    private static GitLabIssueProvider BuildSut(HttpMessageHandler handler)
    {
        GitLabHttpClient gitLabHttpClient = new(
            new HttpClient(handler),
            NullLogger<GitLabHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);
        return new GitLabIssueProvider(
            gitLabHttpClient,
            new ActionableFeedbackPolicy(new FakeTimeProvider(Now)),
            WriteAccessFilters.Create(),
            WriteAccessFilters.CreateTextAcceptance(),
            Token,
            ApiBaseUrl);
    }

    private static Task<Result<IReadOnlyList<ProviderComment>>> ReadIssueFeedbackAsync(GitLabIssueProvider sut) =>
        sut.GetIssueFeedbackAsync(Slug, 7, Since, PostedCommentIds.None, CancellationToken.None);

    private static IReadOnlyList<string> PathsRead(MethodRoutedFakeHandler handler) =>
        [.. handler.Requests.Select(request => request.Path)];

    [Theory]
    [InlineData(50, true)]
    [InlineData(40, true)]
    [InlineData(30, true)]
    [InlineData(20, false)]
    [InlineData(10, false)]
    public async Task WhenTheProjectIsPublic_KeepsANoteOnlyWhenItsAuthorIsDeveloperOrHigher(int accessLevel, bool kept)
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, Notes(Note(1, 42, "alice")))
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, MemberPath(42), HttpStatusCode.OK, Member(accessLevel));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ValueOrThrow().Count.ShouldBe(kept ? 1 : 0);
    }

    [Fact]
    public async Task WhenTheProjectIsInternalAndTheAuthorIsNoMember_ExcludesTheNote()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, Notes(Note(1, 42, "alice")))
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, InternalProject)
            .Respond(HttpMethod.Get, MemberPath(42), HttpStatusCode.NotFound, """{ "message": "404 Not found" }""");
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheProjectIsPrivate_KeepsEveryNoteWithoutAMemberLookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, Notes(Note(1, 42, "alice"), Note(2, 43, "bob")))
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PrivateProject);
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().Count.ShouldBe(2),
            () => PathsRead(handler).ShouldBe([NotesPath, ProjectPath]));
    }

    [Fact]
    public async Task WhenANoteHasNoAuthor_ExcludesItWithoutALookup()
    {
        // Arrange
        const string deletedAccountNote =
            """[{ "id": 1, "body": "ghost", "system": false, "created_at": "2026-06-01T10:00:00Z", "author": null }]""";
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, deletedAccountNote)
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject);
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeEmpty(),
            () => PathsRead(handler).ShouldBe([NotesPath, ProjectPath]));
    }

    [Fact]
    public async Task WhenIssueFeedbackHoldsASystemNote_KeepsItWithoutALookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, Notes(Note(1, 42, "alice", system: true)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().Single().IsSystem.ShouldBeTrue(),
            () => PathsRead(handler).ShouldBe([NotesPath]));
    }

    [Fact]
    public async Task WhenTheIssueIsReadForContent_DecidesAnAccessTokenUsersNoteByItsMembership()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, IssuePath, HttpStatusCode.OK, """{ "iid": 7, "title": "T", "description": "D", "created_at": "2026-05-01T10:00:00Z", "author": { "id": 90, "username": "project_5_bot_abc123" } }""")
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, Notes(Note(1, 90, "project_5_bot_abc123"), Note(2, 91, "group_3_bot_def456")))
            .Respond(HttpMethod.Get, IssuePath + "/resource_label_events", HttpStatusCode.OK, "[]")
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, MemberPath(90), HttpStatusCode.OK, Member(40))
            .Respond(HttpMethod.Get, MemberPath(91), HttpStatusCode.OK, Member(10));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<ProviderIssueContent> result = await sut.GetIssueContentAsync(Slug, 7, CancellationToken.None);

        // Assert
        result.ValueOrThrow().Comments.Select(c => c.AuthorLogin).ShouldBe(["project_5_bot_abc123"]);
    }

    [Fact]
    public async Task WhenTheMemberLookupIsRefused_FailsTheReadAsUnknownNamingMemberRead()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, Notes(Note(1, 42, "alice")))
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, MemberPath(42), HttpStatusCode.Unauthorized, """{ "message": "401 Unauthorized" }""");
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        Error error = result.ShouldBeOfType<Result<IReadOnlyList<ProviderComment>>.Failure>().Error;
        error.ShouldSatisfyAllConditions(
            () => error.Kind.ShouldBe(ErrorKind.Unknown),
            () => error.Message.ShouldStartWith("Reading a comment author's write access failed"),
            () => error.Message.ShouldContain("Member: Read"));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task WhenTheMemberLookupFailsTransiently_FailsTheReadAsTransient(HttpStatusCode status)
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, Notes(Note(1, 42, "alice")))
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, MemberPath(42), status, "{}");
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<IReadOnlyList<ProviderComment>>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }

    [Fact]
    public async Task WhenTheMemberLookupIsRateLimitedWithForbidden_FailsTheReadAsTransient()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, Notes(Note(1, 42, "alice")))
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, MemberPath(42), HttpStatusCode.Forbidden, "{}");
        handler.ResponseHeaders["RateLimit-Remaining"] = "0";
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<IReadOnlyList<ProviderComment>> result = await ReadIssueFeedbackAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<IReadOnlyList<ProviderComment>>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }

    [Fact]
    public async Task WhenAReviewNoteIsByAMemberBelowDeveloper_ExcludesItAndLooksTheAuthorUpById()
    {
        // Arrange
        string discussions = $$"""
            [
              { "notes": [{ "id": 1, "body": "keep", "resolvable": false, "resolved": false, "system": false, "created_at": "2026-08-01T10:00:00Z", "updated_at": "2026-08-01T10:00:00Z", "author": { "id": 42, "username": "alice" } }] },
              { "notes": [{ "id": 2, "body": "drop", "resolvable": false, "resolved": false, "system": false, "created_at": "2026-08-02T10:00:00Z", "updated_at": "2026-08-02T10:00:00Z", "author": { "id": 43, "username": "mallory" } }] }
            ]
            """;
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, DiscussionsPath, HttpStatusCode.OK, discussions)
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, MemberPath(42), HttpStatusCode.OK, Member(30))
            .Respond(HttpMethod.Get, MemberPath(43), HttpStatusCode.OK, Member(20));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<ReviewFeedback> result = await sut.GetReviewFeedbackAsync(
            Slug, MergeRequestUrl, Since, PostedCommentIds.None, CancellationToken.None);

        // Assert
        ReviewFeedback feedback = result.ValueOrThrow();
        feedback.ShouldSatisfyAllConditions(
            () => feedback.Comments.Select(c => c.Body).ShouldBe(["keep"]),
            () => feedback.NewestCommentAt.ShouldBe(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero)));
    }
}
