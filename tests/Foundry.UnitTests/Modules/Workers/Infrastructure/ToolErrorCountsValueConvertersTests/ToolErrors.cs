using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Infrastructure.ToolErrorCountsValueConvertersTests;

public sealed class ToolErrors
{
    private static readonly ValueConverter Converter = ReadConverter();

    private static ValueConverter ReadConverter()
    {
        using FoundryDbContext dbContext = new(
            new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite("Data Source=:memory:").Options);

        return dbContext.Model.FindEntityType(typeof(WorkerRun))!
            .FindProperty(nameof(WorkerRun.ToolErrors))!
            .GetValueConverter()!;
    }

    [Fact]
    public void Counts_AreStoredAsFailedToolCallsAndMissingBinariesObjects()
    {
        // Arrange
        ToolErrorCounts counts = ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Read"] = 1, ["Bash"] = 3 },
            new Dictionary<string, int> { ["python3"] = 2 });

        // Act
        string stored = (string)Converter.ConvertToProvider(counts)!;

        // Assert
        stored.ShouldBe("""{"failedToolCalls":{"Bash":3,"Read":1},"missingBinaries":{"python3":2}}""");
    }

    [Fact]
    public void NoCounts_AreStoredAsEmptyObjects()
    {
        // Act
        string stored = (string)Converter.ConvertToProvider(ToolErrorCounts.None)!;

        // Assert
        stored.ShouldBe("""{"failedToolCalls":{},"missingBinaries":{}}""");
    }

    [Fact]
    public void StoredCounts_ReadBackAsTheSameCounts()
    {
        // Arrange
        ToolErrorCounts counts = ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Bash"] = 3 },
            new Dictionary<string, int> { ["python3"] = 2, ["jq"] = 1 });

        // Act
        object? read = Converter.ConvertFromProvider(Converter.ConvertToProvider(counts));

        // Assert
        read.ShouldBe(counts);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"failedToolCalls":{"Bash":3}}""")]
    [InlineData("""{"failedToolCalls":{"Bash":"3"},"missingBinaries":{}}""")]
    [InlineData("""{"failedToolCalls":{"Bash":0},"missingBinaries":{}}""")]
    public void AnUnreadableStoredValue_ReadsAsUnknown(string stored)
    {
        // Act
        object? read = Converter.ConvertFromProvider(stored);

        // Assert
        read.ShouldBeNull();
    }
}
