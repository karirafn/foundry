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

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.GitHubIssueProviderTests;

/// <summary>
/// A run uses an issue's title and description only when someone with write access wrote their latest version, or
/// added the trigger label after it; in a private repository always.
/// </summary>
public sealed class IssueTextRule
{
    private static readonly Uri ApiBaseUrl = new("https://api.github.com");
    private const string Token = "token";
    private const string RepositoryPath = "/repos/owner/repo";
    private const string IssuePath = "/repos/owner/repo/issues/7";
    private const string CommentsPath = "/repos/owner/repo/issues/7/comments";
    private const string GraphQlPath = "/graphql";
    private const string Opened = "2026-05-01T10:00:00Z";
    private const string Edited = "2026-05-02T10:00:00Z";
    private const string Later = "2026-05-03T10:00:00Z";

    // Response shapes from GitHub REST "Get a repository" and "Get repository permissions for a user".
    private const string PublicRepository = """{ "id": 1, "visibility": "public", "private": false }""";
    private const string InternalRepository = """{ "id": 1, "visibility": "internal", "private": true }""";
    private const string PrivateRepository = """{ "id": 1, "visibility": "private", "private": true }""";

    private static readonly RepositorySlug Slug = RepositorySlug.Create("owner/repo").ValueOrThrow();

    private static string Permission(string permission) =>
        $$"""{ "permission": "{{permission}}", "role_name": "{{permission}}", "user": { "login": "x" } }""";

    private static string PermissionPath(string login) => $"/repos/owner/repo/collaborators/{login}/permission";

    private static string Actor(string? login, string typeName = "User") =>
        login is null ? "null" : $$"""{ "__typename": "{{typeName}}", "login": "{{login}}" }""";

    private static string Labeled(string actor, string createdAt, string label = "foundry") =>
        $$"""{ "__typename": "LabeledEvent", "actor": {{actor}}, "createdAt": "{{createdAt}}", "label": { "name": "{{label}}" } }""";

    private static string Renamed(string actor, string createdAt) =>
        $$"""{ "__typename": "RenamedTitleEvent", "actor": {{actor}}, "createdAt": "{{createdAt}}" }""";

    // Shape of GitHub GraphQL Issue: author, createdAt, editor, lastEditedAt, timelineItems { nodes }.
    private static string History(string author, string? editor = null, string? lastEditedAt = null, params string[] timeline) =>
        $$"""
        { "data": { "repository": { "issue": {
            "author": {{author}},
            "createdAt": "{{Opened}}",
            "editor": {{editor ?? "null"}},
            "lastEditedAt": {{(lastEditedAt is null ? "null" : $"\"{lastEditedAt}\"")}},
            "timelineItems": { "nodes": [{{string.Join(',', timeline)}}] }
        } } } }
        """;

    private static GitHubIssueProvider BuildSut(HttpMessageHandler handler)
    {
        WriteAccessCache cache = WriteAccessFilters.Cache();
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
            new ActionableFeedbackPolicy(TimeProvider.System),
            WriteAccessFilters.Create(cache: cache),
            WriteAccessFilters.CreateTextAcceptance(cache),
            Token,
            ApiBaseUrl);
    }

    private static MethodRoutedFakeHandler PublicIssue(string history) =>
        new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Post, GraphQlPath, HttpStatusCode.OK, history);

    private static Task<Result<bool>> IsAcceptedAsync(GitHubIssueProvider sut) =>
        sut.IsIssueTextAcceptedAsync(Slug, 7, CancellationToken.None);

    private static IReadOnlyList<string> PathsRead(MethodRoutedFakeHandler handler) =>
        [.. handler.Requests.Select(request => request.Path)];

    [Fact]
    public async Task WhenTheRepositoryIsPrivate_AcceptsTheTextReadingOnlyTheVisibility()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PrivateRepository);
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeTrue(),
            () => PathsRead(handler).ShouldBe([RepositoryPath]));
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("write", true)]
    [InlineData("read", false)]
    [InlineData("none", false)]
    public async Task WhenTheIssueWasNeverEdited_ItsAuthorsWriteAccessDecides(string permission, bool accepted)
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("alice")))
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.OK, Permission(permission));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBe(accepted);
    }

    [Fact]
    public async Task WhenTheRepositoryIsInternalAndTheAuthorHasNoWriteAccess_DoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, InternalRepository)
            .Respond(HttpMethod.Post, GraphQlPath, HttpStatusCode.OK, History(Actor("outsider")))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.NotFound, """{ "message": "Not Found" }""");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAPersonWithoutWriteAccessEditedTheDescriptionLast_DoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("owner"), Actor("outsider"), Edited))
            .Respond(HttpMethod.Get, PermissionPath("owner"), HttpStatusCode.OK, Permission("admin"))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAPersonWithWriteAccessEditedAnOutsidersIssueLast_AcceptsTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("outsider"), Actor("owner"), Edited))
            .Respond(HttpMethod.Get, PermissionPath("owner"), HttpStatusCode.OK, Permission("write"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeTrue(),
            () => PathsRead(handler).ShouldNotContain(PermissionPath("outsider")));
    }

    [Fact]
    public async Task WhenAPersonWithWriteAccessRenamedTheIssueAfterAnOutsidersEdit_AcceptsTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(
                Actor("outsider"), Actor("outsider"), Edited, Renamed(Actor("owner"), Later)))
            .Respond(HttpMethod.Get, PermissionPath("owner"), HttpStatusCode.OK, Permission("admin"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeTrue();
    }

    [Fact]
    public async Task WhenAnOutsiderRenamedTheIssueAfterAnEditWithWriteAccess_DoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(
                Actor("owner"), Actor("owner"), Edited, Renamed(Actor("outsider"), Later)))
            .Respond(HttpMethod.Get, PermissionPath("owner"), HttpStatusCode.OK, Permission("admin"))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("none"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Theory]
    [InlineData("foundry")]
    [InlineData("Foundry")]
    public async Task WhenAPersonWithWriteAccessAddedTheTriggerLabelAfterTheLatestChange_AcceptsTheText(string label)
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(
                Actor("outsider"), Actor("outsider"), Edited, Labeled(Actor("owner"), Later, label)))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("read"))
            .Respond(HttpMethod.Get, PermissionPath("owner"), HttpStatusCode.OK, Permission("write"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeTrue();
    }

    [Theory]
    [InlineData(Opened)]
    [InlineData(Edited)]
    public async Task WhenTheTriggerLabelWasAddedNoLaterThanTheLatestChange_DoesNotAcceptTheText(string labeledAt)
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(
                Actor("outsider"), Actor("outsider"), Edited, Labeled(Actor("owner"), labeledAt)))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("read"))
            .Respond(HttpMethod.Get, PermissionPath("owner"), HttpStatusCode.OK, Permission("admin"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAnotherLabelWasAddedByAPersonWithWriteAccess_DoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("outsider"), timeline: Labeled(Actor("owner"), Later, "bug")))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("read"))
            .Respond(HttpMethod.Get, PermissionPath("owner"), HttpStatusCode.OK, Permission("admin"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheTriggerLabelWasAddedByAPersonWithoutWriteAccess_DoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("outsider"), timeline: Labeled(Actor("triager"), Later)))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("read"))
            .Respond(HttpMethod.Get, PermissionPath("triager"), HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheTriggerLabelWasAddedByAGitHubApp_DoesNotAcceptTheTextNorLookItUp()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("outsider"), timeline: Labeled(Actor("labeler", "Bot"), Later)))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeFalse(),
            () => PathsRead(handler).ShouldNotContain(PermissionPath("labeler")));
    }

    [Fact]
    public async Task WhenAGitHubAppOpenedTheIssue_AcceptsTheTextWithoutALookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("dependabot", "Bot")));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeTrue(),
            () => PathsRead(handler).ShouldBe([RepositoryPath, GraphQlPath]));
    }

    [Fact]
    public async Task WhenAGitHubAppEditedTheIssueLast_AcceptsTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("outsider"), Actor("renovate", "Bot"), Edited));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheAuthorIsMissing_DoesNotAcceptTheTextWithoutALookup()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor(null)));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ValueOrThrow().ShouldBeFalse(),
            () => PathsRead(handler).ShouldBe([RepositoryPath, GraphQlPath]));
    }

    [Fact]
    public async Task WhenTheLabellerIsMissing_DoesNotAcceptTheText()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("outsider"), timeline: Labeled(Actor(null), Later)))
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ValueOrThrow().ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheHistoryIsRead_OneQueryAsksForTheAuthorTheEditorAndTheLabelAndRenameEvents()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("dependabot", "Bot")));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        await IsAcceptedAsync(sut);

        // Assert
        string query = handler.Requests.Single(request => request.Path == GraphQlPath).Body.ShouldNotBeNull();
        query.ShouldSatisfyAllConditions(
            () => query.ShouldContain("author {"),
            () => query.ShouldContain("createdAt"),
            () => query.ShouldContain("editor {"),
            () => query.ShouldContain("lastEditedAt"),
            () => query.ShouldContain("timelineItems(last: 100, itemTypes: [LABELED_EVENT, RENAMED_TITLE_EVENT])"));
    }

    [Fact]
    public async Task WhenTheHistoryReadFails_Fails()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.OK, PublicRepository)
            .Respond(HttpMethod.Post, GraphQlPath, HttpStatusCode.BadGateway, "{}");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<bool>.Failure>();
    }

    [Fact]
    public async Task WhenThePermissionLookupFails_Fails()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("alice")))
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.InternalServerError, "{}");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldBeOfType<Result<bool>.Failure>();
    }

    [Fact]
    public async Task WhenTheVisibilityLookupFails_FailsWithoutReadingTheHistory()
    {
        // Arrange
        MethodRoutedFakeHandler handler = new MethodRoutedFakeHandler()
            .Respond(HttpMethod.Get, RepositoryPath, HttpStatusCode.Forbidden, """{ "message": "Resource not accessible" }""");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<bool> result = await IsAcceptedAsync(sut);

        // Assert
        result.ShouldSatisfyAllConditions(
            () => result.ShouldBeOfType<Result<bool>.Failure>(),
            () => PathsRead(handler).ShouldBe([RepositoryPath]));
    }

    [Fact]
    public async Task WhenTheTextIsNotAccepted_TheContentReadFailsSayingSoBeforeReadingComments()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("outsider")))
            .Respond(HttpMethod.Get, IssuePath, HttpStatusCode.OK, """{ "number": 7, "title": "T", "body": "B" }""")
            .Respond(HttpMethod.Get, PermissionPath("outsider"), HttpStatusCode.OK, Permission("read"));
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<ProviderIssueContent> result = await sut.GetIssueContentAsync(Slug, 7, CancellationToken.None);

        // Assert
        Error error = result.ShouldBeOfType<Result<ProviderIssueContent>.Failure>().Error;
        error.ShouldSatisfyAllConditions(
            () => error.ShouldBe(IssueContentErrors.TextNotAccepted()),
            () => error.Kind.ShouldBe(ErrorKind.Unknown),
            () => PathsRead(handler).ShouldNotContain(CommentsPath));
    }

    [Fact]
    public async Task WhenTheAcceptanceReadFails_TheContentReadFailsWithThatError()
    {
        // Arrange
        MethodRoutedFakeHandler handler = PublicIssue(History(Actor("alice")))
            .Respond(HttpMethod.Get, IssuePath, HttpStatusCode.OK, """{ "number": 7, "title": "T", "body": "B" }""")
            .Respond(HttpMethod.Get, PermissionPath("alice"), HttpStatusCode.BadGateway, "{}");
        GitHubIssueProvider sut = BuildSut(handler);

        // Act
        Result<ProviderIssueContent> result = await sut.GetIssueContentAsync(Slug, 7, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<Result<ProviderIssueContent>.Failure>().Error.Kind.ShouldBe(ErrorKind.Transient);
    }
}
