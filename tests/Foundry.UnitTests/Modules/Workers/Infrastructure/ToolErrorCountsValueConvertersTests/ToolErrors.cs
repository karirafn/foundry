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
    public void Counts_AreStoredAsFailedToolCallsMissingBinariesAndStructuredOutputViolationsObjects()
    {
        // Arrange
        ToolErrorCounts counts = ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Read"] = 1, ["Bash"] = 3 },
            new Dictionary<string, int> { ["python3"] = 2 },
            new Dictionary<string, int> { ["/pullRequest/summary"] = 1 });

        // Act
        string stored = (string)Converter.ConvertToProvider(counts)!;

        // Assert
        stored.ShouldBe("""{"failedToolCalls":{"Bash":3,"Read":1},"missingBinaries":{"python3":2},"structuredOutputViolations":{"/pullRequest/summary":1}}""");
    }

    [Fact]
    public void NoCounts_AreStoredAsEmptyObjects()
    {
        // Act
        string stored = (string)Converter.ConvertToProvider(ToolErrorCounts.None)!;

        // Assert
        stored.ShouldBe("""{"failedToolCalls":{},"missingBinaries":{},"structuredOutputViolations":{}}""");
    }

    [Fact]
    public void StoredCounts_ReadBackAsTheSameCounts()
    {
        // Arrange
        ToolErrorCounts counts = ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Bash"] = 3 },
            new Dictionary<string, int> { ["python3"] = 2, ["jq"] = 1 },
            new Dictionary<string, int> { ["/findings/*/summary"] = 2 });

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
    [InlineData("""{"failedToolCalls":{},"missingBinaries":{},"structuredOutputViolations":[]}""")]
    [InlineData("""{"failedToolCalls":{},"missingBinaries":{},"structuredOutputViolations":{"/outcome":0}}""")]
    public void AnUnreadableStoredValue_ReadsAsUnknown(string stored)
    {
        // Act
        object? read = Converter.ConvertFromProvider(stored);

        // Assert
        read.ShouldBeNull();
    }

    [Fact]
    public void AStoredValueWrittenBeforeStructuredOutputViolations_ReadsWithNoViolations()
    {
        // Arrange
        const string stored = """{"failedToolCalls":{"StructuredOutput":2},"missingBinaries":{}}""";

        // Act
        object? read = Converter.ConvertFromProvider(stored);

        // Assert
        read.ShouldBe(ToolErrorCounts.Create(
            new Dictionary<string, int> { ["StructuredOutput"] = 2 },
            new Dictionary<string, int>(),
            new Dictionary<string, int>()));
    }
}
