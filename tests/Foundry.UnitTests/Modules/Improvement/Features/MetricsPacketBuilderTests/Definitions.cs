using System.Reflection;
using System.Text;
using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class Definitions : MetricsPacketBuilderFixture
{
    [Fact]
    public async Task WhenAFamilyHasSeveralEntries_TheRoleJsonStatesItsTemplateOnceAndEachEntryNamesFamilyAndKey()
    {
        // Arrange
        WorkerMetricDefinition implement = WorkerMetricIds.Tokens(WorkerTokenKind.Output, WorkerRunDimension.Role, "implement");
        Workers.Metrics.Add(new WorkerMetric(implement, 10m, 2, []));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Tokens(WorkerTokenKind.Output, WorkerRunDimension.Role, "review"), 4m, 1, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        string json = Encoding.UTF8.GetString(packet.ToJson());
        using JsonDocument document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("definitions").GetProperty("workers.tokens.output.by_role.*").GetString()
            .ShouldBe(implement.Template);
        json.Split("output tokens of the runs in the window whose role is").Length.ShouldBe(2);
        JsonElement review = document.RootElement.GetProperty("entries").EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == "workers.tokens.output.by_role.review");
        (review.GetProperty("family").GetString(), review.GetProperty("key").GetString())
            .ShouldBe(("workers.tokens.output.by_role.*", "review"));
        review.TryGetProperty("definition", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAnEntrysValueIsUnknown_TheRoleJsonWritesItAsNullAndLeavesOutEmptyFields()
    {
        // Arrange
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Cost(WorkerRunDimension.Role, "review"), null, 0, [], unknownCount: 3));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        using JsonDocument document = JsonDocument.Parse(packet.ToJson());
        JsonElement entry = document.RootElement.GetProperty("entries").EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == "workers.cost.by_role.review");
        entry.GetProperty("value").ValueKind.ShouldBe(JsonValueKind.Null);
        entry.GetProperty("unknown_count").GetInt32().ShouldBe(3);
        entry.GetProperty("no_data").GetBoolean().ShouldBeTrue();
        string[] leftOut = ["is_new", "run_ids", "issue_ids", "repository_id", "items"];
        leftOut.Where(name => entry.TryGetProperty(name, out _)).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenEverySourceFamilyIsPopulated_EachEntrysTemplateRendersToItsDefinition()
    {
        // Arrange
        PopulateEverySourceFamily();

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.Entries.ShouldAllBe(e => MetricTemplate.Render(e.Family.Template, e.Family.Key) == e.Definition);
    }

    [Fact]
    public async Task WhenEverySourceFamilyIsPopulated_TheEntriesOfAFamilyShareOneTemplate()
    {
        // Arrange
        PopulateEverySourceFamily();

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        List<string> conflicting = [.. packet.Entries
            .GroupBy(e => e.Family.Name, StringComparer.Ordinal)
            .Where(family => family.Select(e => e.Family.Template).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(family => family.Key)];
        conflicting.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenEverySourceFamilyIsPopulated_EachKeyedEntryBelongsToAGroupedFamily()
    {
        // Arrange
        PopulateEverySourceFamily();

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        List<string> ungrouped = [.. packet.Entries
            .Where(e => e.Family.Key.Length > 0 && e.RepositoryId is null)
            .Where(e => !ImprovementMetricIds.GroupedFamilies.Any(f => e.Id.Value.StartsWith(f.Prefix + ".", StringComparison.Ordinal)))
            .Select(e => e.Id.Value)];
        ungrouped.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenStored_AnEntryKeepsItsResolvedDefinition()
    {
        // Arrange
        WorkerMetricDefinition definition = WorkerMetricIds.Failures("implement", "timeout");
        Workers.Metrics.Add(new WorkerMetric(definition, 1m, 4, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        using JsonDocument stored = JsonDocument.Parse(PacketJson.SerializeEntries(packet.Entries));
        stored.RootElement.EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == "workers.failures.implement.timeout")
            .GetProperty("definition").GetString()
            .ShouldBe("(1) implement runs that failed in the window with category timeout; "
                + "denominator: implement runs that completed or failed in the window.");
    }

    [Fact]
    public void WhenAStoredEntryHasNoFamily_ItIsItsOwnFamilyWithAnEmptyKey()
    {
        // Arrange
        const string stored = """
            [{"id":"workers.friction.tooling","definition":"(8) Old text.","value":1,"denominator":2,"no_data":false,
              "unknown_count":0,"is_new":false,"run_ids":[],"issue_ids":[],"repository_id":null,"items":[]}]
            """;

        // Act
        MetricEntry entry = PacketJson.DeserializeEntries(stored).ShouldHaveSingleItem();

        // Assert
        entry.Family.ShouldBe(new EntryFamily("workers.friction.tooling", string.Empty, "(8) Old text."));
    }

    /// <summary>
    /// Adds one figure of every definition the Workers and Issues Contracts declare, a missed change and a merged issue
    /// with its reviewed change.
    /// </summary>
    private void PopulateEverySourceFamily()
    {
        foreach (WorkerMetricDefinition definition in DefinitionsOf<WorkerMetricDefinition>(typeof(WorkerMetricIds)))
        {
            Workers.Metrics.Add(new WorkerMetric(definition, 1m, 2, [WorkerRunId.New()]));
        }

        foreach (IssueMetricDefinition definition in DefinitionsOf<IssueMetricDefinition>(typeof(IssueMetricIds)))
        {
            Issues.Metrics.Add(new IssueMetric(definition, 1m, 2, [IssueId.New()]));
        }

        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.FlakyChecks, 1m, 2, [IssueId.New()], repositoryId));
        Webhooks.Counts.Add(new MissedWebhookChangeCount(repositoryId, MissedChangeCategory.Review, 3));

        IssueId mergedIssueId = IssueId.New();
        Issues.Merged.Add(new MergedIssue(mergedIssueId, repositoryId, Now.AddHours(-1), Kind: null));
        Workers.ReviewedChanges.Add(new ReviewedChange(
            mergedIssueId.Value,
            WorkerRunId.New(),
            Now.AddHours(-2),
            [],
            [new ReviewedLineRange("src/a.cs", 1, 3, ReviewedPathClass.Production)]));
    }

    private static IEnumerable<T> DefinitionsOf<T>(Type ids)
    {
        foreach (PropertyInfo property in ids.GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(T)))
        {
            yield return (T)property.GetValue(null)!;
        }

        foreach (MethodInfo method in ids.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(T) && !m.IsSpecialName))
        {
            object[] arguments = [.. method.GetParameters().Select(p => SampleOf(p.ParameterType))];
            yield return (T)method.Invoke(null, arguments)!;
        }
    }

    private static object SampleOf(Type type) =>
        type == typeof(string) ? "sample"
        : type == typeof(int) ? 2
        : type.IsEnum ? Enum.GetValues(type).GetValue(0)!
        : throw new NotSupportedException($"No sample argument for {type}.");
}
