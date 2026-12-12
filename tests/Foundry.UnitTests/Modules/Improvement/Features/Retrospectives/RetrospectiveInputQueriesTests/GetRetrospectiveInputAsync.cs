using System.Text.Json;

using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives.RetrospectiveInputQueriesTests;

public sealed class GetRetrospectiveInputAsync : RetrospectiveDatabase
{
    private async Task<RetrospectiveInput?> GetAsync(Guid auditId)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        return await new RetrospectiveInputQueries(dbContext).GetRetrospectiveInputAsync(auditId, Ct);
    }

    [Fact]
    public async Task WhenTheAuditIsRunning_ReturnsItsPacketAndTheInputFixedAtOpening()
    {
        // Arrange
        Audit audit = await OpenAuditAsync([Entry("e1")]);

        // Act
        RetrospectiveInput? input = await GetAsync(audit.Id.Value);

        // Assert
        input.ShouldNotBeNull();
        using JsonDocument packet = JsonDocument.Parse(input.PacketJson);
        input.ShouldSatisfyAllConditions(
            () => input.AuditId.ShouldBe(audit.Id.Value),
            () => packet.RootElement.GetProperty("audit_id").GetGuid().ShouldBe(audit.Id.Value),
            () => input.SuggestionsJson.ShouldBe("{\"open\":[]}"),
            () => input.RepositoriesJson.ShouldBe("[]"),
            () => input.TrackRecordJson.ShouldBeNull(),
            () => input.Source.ShouldBe(new RetrospectiveSource.Unavailable(SourceUnavailableReasons.RepositoryUnset)));
    }

    [Fact]
    public async Task WhenTheAuditWasStoredBeforeFrictionNotes_LoadsWithNoFrictionDocument()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            const string StoredBeforeFriction =
                "{\"suggestions_json\":\"{\\\"open\\\":[]}\",\"repositories_json\":\"[]\",\"track_record_json\":\"{}\","
                + "\"suggestion_ids\":[],\"repository_ids\":[],\"source_repository_id\":null,"
                + "\"source_unavailable_reason\":\"repository_unset\"}";
            await dbContext.Database.ExecuteSqlAsync($"UPDATE audits SET input = {StoredBeforeFriction}", Ct);
        }

        // Act
        RetrospectiveInput? input = await GetAsync(audit.Id.Value);

        // Assert
        input.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => input.TrackRecordJson.ShouldBe("{}"),
            () => input.FrictionJson.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTheAuditNamesASourceRepository_ReturnsIt()
    {
        // Arrange
        Guid repositoryId = Guid.NewGuid();
        Audit audit = await OpenAuditAsync(sourceRepositoryId: repositoryId);

        // Act
        RetrospectiveInput? input = await GetAsync(audit.Id.Value);

        // Assert
        input.ShouldNotBeNull().Source.ShouldBe(new RetrospectiveSource.Repository(repositoryId));
    }

    [Fact]
    public async Task WhenTheAuditHasEnded_ReturnsNull()
    {
        // Arrange
        Audit audit = await OpenAuditAsync();
        await using (FoundryDbContext dbContext = CreateDbContext())
        {
            Audit stored = await dbContext.Set<Audit>().FindAsync([audit.Id], Ct) ?? throw new InvalidOperationException();
            stored.Fail(Guid.NewGuid(), "timed_out", null, OpenedAt.AddHours(1));
            await dbContext.SaveChangesAsync(Ct);
        }

        // Act
        RetrospectiveInput? input = await GetAsync(audit.Id.Value);

        // Assert
        input.ShouldBeNull();
    }

    [Fact]
    public async Task WhenNoSuchAuditExists_ReturnsNull()
    {
        // Act
        RetrospectiveInput? input = await GetAsync(Guid.NewGuid());

        // Assert
        input.ShouldBeNull();
    }
}
