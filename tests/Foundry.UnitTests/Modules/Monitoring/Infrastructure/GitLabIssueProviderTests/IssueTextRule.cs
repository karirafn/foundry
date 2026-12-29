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

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitLabIssueProviderTests;

/// <summary>
/// A run uses an issue's title and description only when someone with write access wrote their latest version, or
/// added the trigger label after it; in a private project always.
/// </summary>
public sealed class IssueTextRule
{
    private static readonly Uri ApiBaseUrl = new("https://gitlab.com/api/v4");
    private const string Token = "token";
    private const string ProjectPath = "/api/v4/projects/group%2Fproject";
    private const string IssuePath = ProjectPath + "/issues/7";
    private const string NotesPath = IssuePath + "/notes";
    private const string LabelEventsPath = IssuePath + "/resource_label_events";
    private const string Opened = "2026-05-01T10:00:00Z";
    private const string Edited = "2026-05-02T10:00:00Z";
    private const string Later = "2026-05-03T10:00:00Z";
    private const long Outsider = 41;
    private const long Developer = 42;

    // System note bodies as GitLab's SystemNotes::IssuablesService writes them.
    private const string DescriptionChanged = "changed the description";
    private const string TitleChanged = "changed title from **{-Old-}** to **{+New+}**";
    private const string ChecklistItemMarked = "marked the checklist item **Retry** as completed";
    private const string TaskTableItemMarked = "marked the task table item **Retry** as incomplete";
    private const string Assigned = "assigned to @alice";

    // Response shapes from GitLab "Projects API" GET /projects/:id and "Project members API" GET /projects/:id/members/all/:user_id.
    private const string PublicProject = """{ "id": 5, "visibility": "public" }""";
    private const string PrivateProject = """{ "id": 5, "visibility": "private" }""";

    private static readonly RepositorySlug Slug = RepositorySlug.Create("group/project").ValueOrThrow();

    private static string Member(int accessLevel) =>
        $$"""{ "id": 1, "username": "x", "state": "active", "access_level": {{accessLevel}} }""";

    private static string MemberPath(long userId) => $"{ProjectPath}/members/all/{userId}";

    private static string User(long? id) => id is null ? "null" : $$"""{ "id": {{id}}, "username": "user{{id}}" }""";

    // Shape of GitLab "Issues API" GET /projects/:id/issues/:issue_iid.
    private static string Issue(long? authorId) =>
        $$"""{ "iid": 7, "title": "T", "description": "D", "created_at": "{{Opened}}", "author": {{User(authorId)}} }""";

    // Shape of GitLab "Notes API" GET /projects/:id/issues/:issue_iid/notes.
    private static string SystemNote(long id, string body, long? userId, string createdAt) =>
        $$"""{ "id": {{id}}, "body": "{{body}}", "system": true, "created_at": "{{createdAt}}", "author": {{User(userId)}} }""";

    // Shape of GitLab "Resource label events API" GET /projects/:id/issues/:issue_iid/resource_label_events.
    private static string LabelEvent(long id, long? userId, string createdAt, string action = "add", string label = "foundry") =>
        $$"""{ "id": {{id}}, "user": {{User(userId)}}, "created_at": "{{createdAt}}", "resource_type": "Issue", "resource_id": 7, "label": { "id": 3, "name": "{{label}}" }, "action": "{{action}}" }""";

    private static string List(params string[] items) => $"[{string.Join(',', items)}]";

    private static string FullPage(Func<int, string> item) => List([.. Enumerable.Range(1, 100).Select(item)]);

    private static GitLabIssueProvider BuildSut(HttpMessageHandler handler)
    {
        WriteAccessCache cache = WriteAccessFilters.Cache();
        GitLabHttpClient gitLabHttpClient = new(
            new HttpClient(handler),
            NullLogger<GitLabHttpClient>.Instance,
            new DefaultBranchCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            new InMemoryProviderRateBudget(),
            TimeProvider.System);
        return new GitLabIssueProvider(
            gitLabHttpClient,
            new ActionableFeedbackPolicy(TimeProvider.System),
            WriteAccessFilters.Create(cache: cache),
            WriteAccessFilters.CreateTextAcceptance(cache),
            Token,
            ApiBaseUrl);
    }

    private static MethodRoutedFakeHandler PublicIssue(long? authorId, string notes = "[]", string labelEvents = "[]") =>
        new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, IssuePath, HttpStatusCode.OK, Issue(authorId))
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, notes)
            .Respond(HttpMethod.Get, LabelEventsPath, HttpStatusCode.OK, labelEvents)
            .Respond(HttpMethod.Get, MemberPath(Outsider), HttpStatusCode.OK, Member(20))
            .Respond(HttpMethod.Get, MemberPath(Developer), HttpStatusCode.OK, Member(30));

    private static Task<Result<bool>> IsAcceptedAsync(GitLabIssueProvider sut) =>
        sut.IsIssueTextAcceptedAsync(Slug, 7, CancellationToken.None);

    private static IReadOnlyList<string> PathsRead(MethodRoutedFakeHandler handler) =>
        [.. handler.Requests.Select(request => request.Path)];

    [Fact]
    public async Task WhenTheProjectIsPrivate_AcceptsTheTextReadingOnlyTheVisibility()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PrivateProject);
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeTrue(),
            () => PathsRead(handler).ShouldBe([ProjectPath]));
    }

    [Theory]
    [InlineData(Developer, true)]
    [InlineData(Outsider, false)]
    public async Task WhenTheIssueWasNeverEdited_ItsAuthorsAccessDecides(long authorId, bool accepted)
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(authorId, notes: List(SystemNote(1, Assigned, Outsider, Later)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBe(accepted);
    }

    [Theory]
    [InlineData(DescriptionChanged)]
    [InlineData(TitleChanged)]
    [InlineData(ChecklistItemMarked)]
    [InlineData(TaskTableItemMarked)]
    [InlineData("**changed the description**")]
    public async Task WhenAnOutsiderChangedTheTextLast_DoesNotAcceptTheText(string body)
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(
            Developer,
            notes: List(SystemNote(2, Assigned, Developer, Later), SystemNote(1, body, Outsider, Edited)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenADeveloperChangedAnOutsidersIssueLast_AcceptsTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(
            Outsider,
            notes: List(SystemNote(2, TitleChanged, Developer, Later), SystemNote(1, DescriptionChanged, Outsider, Edited)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeTrue(),
            () => PathsRead(handler).ShouldNotContain(MemberPath(Outsider)));
    }

    [Fact]
    public async Task WhenADeveloperAddedTheTriggerLabelAfterTheLatestChange_AcceptsTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(
            Outsider,
            notes: List(SystemNote(1, DescriptionChanged, Outsider, Edited)),
            labelEvents: List(LabelEvent(1, Developer, Later, label: "Foundry")));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeTrue();
    }

    [Theory]
    [InlineData(Edited, "add", "foundry", Developer)]
    [InlineData(Later, "remove", "foundry", Developer)]
    [InlineData(Later, "add", "bug", Developer)]
    [InlineData(Later, "add", "foundry", Outsider)]
    public async Task WhenNoDeveloperAddedTheTriggerLabelAfterTheLatestChange_DoesNotAcceptTheText(
        string labeledAt,
        string action,
        string label,
        long labeller)
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(
            Outsider,
            notes: List(SystemNote(1, DescriptionChanged, Outsider, Edited)),
            labelEvents: List(LabelEvent(1, labeller, labeledAt, action, label)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheNewestTriggerLabelWasAddedByAnOutsider_DoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(
            Outsider,
            labelEvents: List(LabelEvent(1, Developer, Edited), LabelEvent(2, Outsider, Later)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheAuthorIsMissing_DoesNotAcceptTheTextWithoutALookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(authorId: null);
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeFalse(),
            () => PathsRead(handler).ShouldNotContain(path => path.Contains("/members/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task WhenTheEditorIsMissing_DoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(Developer, notes: List(SystemNote(1, DescriptionChanged, null, Edited)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheSystemNotesRunPastThePageLimit_AuthorshipDoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(
            Developer,
            notes: FullPage(id => SystemNote(id, Assigned, Developer, Edited)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeFalse(),
            () => PathsRead(handler).Count(path => path == NotesPath).ShouldBe(10));
    }

    [Theory]
    [InlineData(Later, true)]
    [InlineData(Edited, false)]
    public async Task WhenTheSystemNotesRunPastThePageLimit_ADevelopersLabelAfterEveryNoteReadStillAcceptsTheText(
        string labeledAt,
        bool accepted)
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(
            Outsider,
            notes: FullPage(id => SystemNote(id, Assigned, Outsider, Edited)),
            labelEvents: List(LabelEvent(1, Developer, labeledAt)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBe(accepted);
    }

    [Fact]
    public async Task WhenTheLabelEventsRunPastThePageLimit_TheLabelAcceptsNothing()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(
            Outsider,
            labelEvents: FullPage(id => LabelEvent(id, Developer, Later)));
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeFalse(),
            () => PathsRead(handler).Count(path => path == LabelEventsPath).ShouldBe(10));
    }

    [Fact]
    public async Task WhenTheHistoryIsRead_ReadsTheIssueItsActivityNewestFirstThenItsLabelEvents()
    {
        // Arrange
        SequentialFakeHandler handler = new([
            (HttpStatusCode.OK, PublicProject),
            (HttpStatusCode.OK, Issue(Developer)),
            (HttpStatusCode.OK, "[]"),
            (HttpStatusCode.OK, "[]"),
            (HttpStatusCode.OK, Member(30))]);
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        await IsAcceptedAsync(sut);

        // Assert
        handler.Requests.Take(4).Select(request => request.RequestUri!.PathAndQuery).ShouldBe(
        [
            ProjectPath,
            IssuePath,
            NotesPath + "?activity_filter=only_activity&sort=desc&order_by=created_at&per_page=100&page=1",
            LabelEventsPath + "?per_page=100&page=1",
        ]);
    }

    [Fact]
    public async Task WhenTheLabelEventsReadFails_Fails()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, IssuePath, HttpStatusCode.OK, Issue(Developer))
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, "[]")
            .Respond(HttpMethod.Get, LabelEventsPath, HttpStatusCode.InternalServerError, "{}");
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<bool>.Failure>();
    }

    [Fact]
    public async Task WhenTheMemberLookupFails_Fails()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, ProjectPath, HttpStatusCode.OK, PublicProject)
            .Respond(HttpMethod.Get, IssuePath, HttpStatusCode.OK, Issue(Developer))
            .Respond(HttpMethod.Get, NotesPath, HttpStatusCode.OK, "[]")
            .Respond(HttpMethod.Get, LabelEventsPath, HttpStatusCode.OK, "[]")
            .Respond(HttpMethod.Get, MemberPath(Developer), HttpStatusCode.Unauthorized, """{ "message": "401 Unauthorized" }""");
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<bool>.Failure>();
    }

    [Fact]
    public async Task WhenTheTextIsNotAccepted_TheContentReadFailsSayingSo()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(Outsider);
        GitLabIssueProvider sut = BuildSut(handler);

        // Act
        Result<ProviderIssueContent> result = await sut.GetIssueContentAsync(Slug, 7, CancellationToken.None);

        // Assert
        Error error = result.ShouldBeOfType<Result<ProviderIssueContent>.Failure>().Error;
        error.ShouldSatisfyAllConditions(
            () => error.ShouldBe(IssueContentErrors.TextNotAccepted()),
            () => error.Kind.ShouldBe(ErrorKind.Unknown));
    }
}
