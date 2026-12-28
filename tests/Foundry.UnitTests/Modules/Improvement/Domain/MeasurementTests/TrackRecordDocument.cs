using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.MeasurementTests;

public sealed class TrackRecordDocument
{
    private static readonly DateTimeOffset MergedAt = RaisedAt.AddDays(2);

    internal static Suggestion Measured(decimal afterValue, DateTimeOffset measuredAt)
    {
        Suggestion suggestion = RaiseOpen(Entry("e1"), benefit: 4, target: Foundry.Modules.Monitoring.Contracts.MonitoredRepositoryId.New());
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, RaisedAt.AddDays(1)).ShouldBeTrue();
        suggestion.MarkMerged(MergedAt, pullRequestUrl: null).ShouldBeTrue();
        MeasuredEntry entry = MeasuredEntry.Compare(
            "e1",
            "definition of e1",
            new WindowFigure(5m, 20m, MetricDirection.LowerIsBetter),
            new WindowFigure(afterValue, 20m, MetricDirection.LowerIsBetter));
        suggestion.MarkMeasured(Measurement.Over(MergedAt, MergedAt.AddDays(30), [entry]), measuredAt).ShouldBeTrue();
        return suggestion;
    }

    [Fact]
    public void WhenNoSuggestionIsMeasured_IsNull()
    {
        // Act & Assert
        TrackRecord.ToJson([RaiseOpen(Entry("e1"))]).ShouldBeNull();
    }

    [Fact]
    public void WhenSuggestionsAreMeasured_ListsThemNewestFirstWithTheirBeforeAndAfter()
    {
        // Arrange
        Suggestion older = Measured(afterValue: 1m, MergedAt.AddDays(31));
        Suggestion newer = Measured(afterValue: 9m, MergedAt.AddDays(32));

        // Act
        using JsonDocument document = JsonDocument.Parse(TrackRecord.ToJson([older, newer]).ShouldNotBeNull());

        // Assert
        JsonElement[] measured = [.. document.RootElement.GetProperty("measured").EnumerateArray()];
        JsonElement first = measured[0];
        JsonElement entry = first.GetProperty("entries")[0];
        measured.ShouldSatisfyAllConditions(
            () => measured.Select(m => m.GetProperty("id").GetGuid()).ShouldBe([newer.Id.Value, older.Id.Value]),
            () => first.GetProperty("title").GetString().ShouldBe(newer.Title.Value),
            () => first.GetProperty("type").GetString().ShouldBe("feature"),
            () => first.GetProperty("benefit").GetInt32().ShouldBe(4),
            () => first.GetProperty("outcome").GetString().ShouldBe("no_improvement"),
            () => measured[1].GetProperty("outcome").GetString().ShouldBe("helped"),
            () => first.GetProperty("measured_at").GetDateTimeOffset().ShouldBe(MergedAt.AddDays(32)),
            () => entry.GetProperty("entry_id").GetString().ShouldBe("e1"),
            () => entry.GetProperty("decides").GetBoolean().ShouldBeTrue(),
            () => entry.GetProperty("before").GetProperty("rate").GetDecimal().ShouldBe(0.25m),
            () => entry.GetProperty("after").GetProperty("value").GetDecimal().ShouldBe(9m));
    }

    [Fact]
    public void WhenCounted_HelpedIsOverHelpedOrNoImprovementAndEveryMeasuredSuggestionIsAnItem()
    {
        // Arrange
        Suggestion helped = Measured(afterValue: 1m, MergedAt.AddDays(31));
        Suggestion notHelped = Measured(afterValue: 9m, MergedAt.AddDays(32));

        // Act
        (int Helped, int Decided, IReadOnlyList<string> Items) count = TrackRecord.Count([helped, notHelped]);

        // Assert
        count.Helped.ShouldBe(1);
        count.Decided.ShouldBe(2);
        count.Items.ShouldBe([$"{notHelped.Id.Value} no_improvement", $"{helped.Id.Value} helped"]);
    }
}
