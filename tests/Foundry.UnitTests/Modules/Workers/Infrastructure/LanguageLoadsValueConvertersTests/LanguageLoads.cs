using Foundry.Modules.Workers.Domain.Entities;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.LanguageLoadsValueConvertersTests;

public sealed class LanguageLoads
{
    private static readonly ValueConverter Converter = ReadConverter();

    private static ValueConverter ReadConverter()
    {
        using FoundryDbContext dbContext = new(
            new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite("Data Source=:memory:").Options);

        return dbContext.Model.FindEntityType(typeof(WorkerRun))!
            .FindProperty(nameof(WorkerRun.LanguageRulesLoaded))!
            .GetValueConverter()!;
    }

    [Fact]
    public void Names_AreStoredAsAJsonArray()
    {
        // Arrange
        string[] names = ["csharp-unions", "zeta"];

        // Act
        string stored = (string)Converter.ConvertToProvider(names)!;

        // Assert
        stored.ShouldBe("""["csharp-unions","zeta"]""");
    }

    [Fact]
    public void NoNames_AreStoredAsAnEmptyArray()
    {
        // Act
        string stored = (string)Converter.ConvertToProvider(Array.Empty<string>())!;

        // Assert
        stored.ShouldBe("[]");
    }

    [Fact]
    public void StoredNames_ReadBackAsTheSameNames()
    {
        // Act
        object? read = Converter.ConvertFromProvider("""["csharp-unions"]""");

        // Assert
        read.ShouldBeAssignableTo<IReadOnlyList<string>>().ShouldBe(["csharp-unions"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("[null]")]
    public void AnUnreadableStoredValue_ReadsAsUnknown(string stored)
    {
        // Act
        object? read = Converter.ConvertFromProvider(stored);

        // Assert
        read.ShouldBeNull();
    }
}
