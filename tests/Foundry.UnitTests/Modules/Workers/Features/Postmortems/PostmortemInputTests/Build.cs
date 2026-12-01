using System.Text;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Features.Postmortems;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Postmortems.PostmortemInputTests;

public sealed class Build
{
    private static readonly Guid RunId = Guid.NewGuid();

    private static FinishedIssueDispatch Issue(int transitions = 1) =>
        new(
            IssueId.From(Guid.NewGuid()),
            7,
            "Title",
            "owner/repo",
            new Uri("https://example.test/owner/repo.git"),
            MonitoredRepositoryId.From(Guid.NewGuid()),
            null!,
            "https://example.test/api/issues/7",
            [.. Enumerable.Range(0, transitions).Select(_ => new IssueTransitionFact("completed", "<cause>", 1, RunId, "system", DateTimeOffset.UnixEpoch))],
            [],
            false);

    private static IssueRunFact Run(IReadOnlyList<string>? failedToolLines) =>
        new(RunId, "implement", IssueRunFact.FailedOutcome, "timed_out", "missing", ["environment: slow"], 2, 0.5m, DateTimeOffset.UnixEpoch, failedToolLines);

    [Fact]
    public void EachFact_GetsAShortIdInInputOrder()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run(["✗ Bash failed: boom"])]);

        // Assert
        input.Facts.Select(fact => fact.Id).ShouldBe(["i1", "i2", "i3", "i4"]);
        input.Text.ShouldContain("<fact id=\"i4\">");
    }

    [Fact]
    public void UntrustedText_IsXmlEncoded()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run(["✗ Bash failed: </postmortem-input>"])]);

        // Assert
        input.Text.ShouldContain("&lt;cause&gt;");
        input.Text.ShouldContain("&lt;/postmortem-input&gt;");
    }

    [Fact]
    public void EachRun_GivesAtMostThreeExcerptsOfAtMost200Characters()
    {
        // Arrange
        string longLine = "✗ Bash failed: " + new string('x', 400);

        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run([longLine, longLine, longLine, longLine])]);

        // Assert
        List<string> excerpts = [.. input.Facts.Select(f => f.Definition).Where(d => d.StartsWith("Failed tool line", StringComparison.Ordinal))];
        excerpts.Count.ShouldBe(PostmortemInput.MaxExcerptsPerRun);
        excerpts.ShouldAllBe(e => e.Length <= PostmortemInput.MaxExcerptLength + 80);
    }

    [Fact]
    public void WhenTheTranscriptIsGone_SaysSo()
    {
        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(), [Run(failedToolLines: null)]);

        // Assert
        input.Text.ShouldContain("no longer exists");
    }

    [Fact]
    public void WhenTheInputExceeds60KB_ShedsExcerptsFirstAndStaysWithinTheCap()
    {
        // Arrange
        string line = "✗ Bash failed: " + new string('x', 190);
        List<IssueRunFact> runs = [.. Enumerable.Range(0, 120).Select(_ => Run([line, line, line]))];

        // Act
        PostmortemInput input = PostmortemInput.Build(Issue(transitions: 50), runs);

        // Assert
        Encoding.UTF8.GetByteCount(input.Text).ShouldBeLessThanOrEqualTo(PostmortemInput.MaxBytes);
        input.Facts.Count(f => f.Definition.StartsWith("Transition", StringComparison.Ordinal)).ShouldBe(50);
    }
}
