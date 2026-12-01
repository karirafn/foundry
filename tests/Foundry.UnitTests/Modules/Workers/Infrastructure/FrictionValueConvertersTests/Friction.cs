using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.FrictionValueConvertersTests;

public sealed class Friction
{
    private static readonly ValueConverter Converter = ReadConverter();

    private static ValueConverter ReadConverter()
    {
        using FoundryDbContext dbContext = new(
            new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite("Data Source=:memory:").Options);

        return dbContext.Model.FindEntityType(typeof(WorkerRun))!
            .FindProperty(nameof(WorkerRun.Friction))!
            .GetValueConverter()!;
    }

    private static IReadOnlyList<FrictionItem> Read(string json) =>
        VerdictFrictionReader.TryRead(JsonNode.Parse(json)).ShouldNotBeNull();

    [Fact]
    public void Items_AreStoredAsAnArrayOfSchemaCategoriesAndNotes()
    {
        // Arrange
        IReadOnlyList<FrictionItem> friction = Read("""[{"category":"unclear_spec","note":"Named a missing file."}]""");

        // Act
        string stored = (string)Converter.ConvertToProvider(friction)!;

        // Assert
        stored.ShouldBe("""[{"category":"unclear_spec","note":"Named a missing file."}]""");
    }

    [Fact]
    public void NoItems_AreStoredAsAnEmptyArray()
    {
        // Act
        string stored = (string)Converter.ConvertToProvider(Read("[]"))!;

        // Assert
        stored.ShouldBe("[]");
    }

    [Fact]
    public void StoredItems_ReadBackAsTheSameItems()
    {
        // Arrange
        IReadOnlyList<FrictionItem> friction =
            Read("""[{"category":"environment","note":"Docker was down."},{"category":"other","note":"x"}]""");

        // Act
        object? read = Converter.ConvertFromProvider(Converter.ConvertToProvider(friction));

        // Assert
        read.ShouldBeAssignableTo<IReadOnlyList<FrictionItem>>().ShouldNotBeNull().ShouldBe(friction);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""[{"category":"tooling","note":"a"}]""")]
    [InlineData("""[{"category":"other"}]""")]
    [InlineData("""[{"category":"other","note":""}]""")]
    public void AnUnreadableStoredValue_ReadsAsUnknown(string stored)
    {
        // Act
        object? read = Converter.ConvertFromProvider(stored);

        // Assert
        read.ShouldBeNull();
    }
}
