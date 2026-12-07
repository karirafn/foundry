using System.Globalization;
using System.Text;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Infrastructure;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure.FailedTestScannerTests;

public sealed class Scan
{
    private static IReadOnlyList<FailedTest> ScanText(string text)
    {
        FailedTestScanner scanner = new();
        scanner.AddText(text);
        return scanner.Complete();
    }

    [Fact]
    public void WhenAVsTestFailedLineIsFollowedByAnErrorMessage_KeepsTheNameAndTheMessage()
    {
        // Arrange
        const string log = """
              Passed MyTests.Subtracts [2 ms]
              Failed MyTests.Adds [193 ms]
              Error Message:
               Assert.Equal() Failure: Values differ
            Expected: 1
            Actual:   2
              Stack Trace:
                 at MyTests.Adds() in /src/AddsTests.cs:line 12
            """;

        // Act
        IReadOnlyList<FailedTest> tests = ScanText(log);

        // Assert
        tests.ShouldBe([new FailedTest("MyTests.Adds", "Assert.Equal() Failure: Values differ\nExpected: 1\nActual:   2")]);
    }

    [Fact]
    public void WhenAVsTestFailedLineHasNoErrorMessage_KeepsTheNameWithAnEmptyMessage()
    {
        // Act
        IReadOnlyList<FailedTest> tests = ScanText("  Failed MyTests.Adds [< 1 ms]\nTotal tests: 3\n");

        // Assert
        tests.ShouldBe([new FailedTest("MyTests.Adds", string.Empty)]);
    }

    [Fact]
    public void WhenATestingPlatformFailedLineIsFollowedByIndentedLines_KeepsThemUpToTheFirstStackFrame()
    {
        // Arrange
        const string log = """
            failed MyTests.Adds(a: 1, b: "x y") (193ms)
              Assert.Equal() Failure: Values differ
              Expected: 1
              Actual:   2
                at MyTests.Adds() in /src/AddsTests.cs:line 12
                at System.RuntimeMethodHandle.InvokeMethod()
            passed MyTests.Subtracts (2ms)
            """;

        // Act
        IReadOnlyList<FailedTest> tests = ScanText(log);

        // Assert
        tests.ShouldBe([new FailedTest(
            "MyTests.Adds(a: 1, b: \"x y\")",
            "Assert.Equal() Failure: Values differ\nExpected: 1\nActual:   2")]);
    }

    [Fact]
    public void WhenATestingPlatformMessageMeetsAnUnindentedLine_EndsTheMessageThere()
    {
        // Act
        IReadOnlyList<FailedTest> tests = ScanText("failed MyTests.Adds (1s 20ms)\n  boom\nTest run summary: Failed!\n");

        // Assert
        tests.ShouldBe([new FailedTest("MyTests.Adds", "boom")]);
    }

    [Fact]
    public void WhenLinesCarryAnActionsTimestampAndAnsiColours_StripsThemBeforeMatching()
    {
        // Arrange
        const string log = "2026-12-07T12:00:00.1234567Z \u001b[31mfailed MyTests.Adds (193ms)\u001b[0m\r\n"
            + "2026-12-07T12:00:00.1234568Z   \u001b[31mAssert.True() Failure\u001b[0m\r\n"
            + "2026-12-07T12:00:00.1234569Z     at MyTests.Adds()\r\n";

        // Act
        IReadOnlyList<FailedTest> tests = ScanText(log);

        // Assert
        tests.ShouldBe([new FailedTest("MyTests.Adds", "Assert.True() Failure")]);
    }

    [Theory]
    [InlineData("failed to restore packages (exit code 1)")]
    [InlineData("Build FAILED.")]
    [InlineData("Failed to start the test host [see above]")]
    [InlineData("error CS1002: ; expected")]
    public void WhenALineIsNotATestResult_SkipsIt(string line)
    {
        // Act
        IReadOnlyList<FailedTest> tests = ScanText($"{line}\n");

        // Assert
        tests.ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheSameTestFailsTwice_KeepsOnlyTheFirst()
    {
        // Arrange
        FailedTestScanner scanner = new();
        scanner.AddText("failed MyTests.Adds (1ms)\n  first\n");

        // Act
        scanner.AddText("failed MyTests.Adds (1ms)\n  second\n");

        // Assert
        scanner.Complete().ShouldBe([new FailedTest("MyTests.Adds", "first")]);
    }

    [Fact]
    public void WhenATextEndsInsideAMessage_DoesNotCarryTheMessageIntoTheNextText()
    {
        // Arrange
        FailedTestScanner scanner = new();
        scanner.AddText("failed MyTests.Adds (1ms)\n  head message");

        // Act
        scanner.AddText("  unrelated indented line\nfailed MyTests.Subtracts (1ms)\n  tail message\n");

        // Assert
        scanner.Complete().ShouldBe([
            new FailedTest("MyTests.Adds", "head message"),
            new FailedTest("MyTests.Subtracts", "tail message"),
        ]);
    }

    [Fact]
    public void WhenAMessageRunsPastItsCap_StopsKeepingLinesOnceTheCapIsReached()
    {
        // Arrange
        string line = new('x', 600);
        string log = $"failed MyTests.Adds (1ms)\n  {line}\n  {line}\n  {line}\n";

        // Act
        FailedTest test = ScanText(log).ShouldHaveSingleItem();

        // Assert
        test.Message.ShouldBe($"{line}\n{line}");
    }

    [Fact]
    public void WhenMoreTestsFailThanTheCap_KeepsTheFirstOnes()
    {
        // Arrange
        StringBuilder log = new();
        for (int index = 0; index < FailedTestScanner.MaxTests + 5; index++)
        {
            log.Append(CultureInfo.InvariantCulture, $"failed MyTests.Case{index} (1ms)\n");
        }

        // Act
        IReadOnlyList<FailedTest> tests = ScanText(log.ToString());

        // Assert
        tests.ShouldSatisfyAllConditions(
            () => tests.Count.ShouldBe(FailedTestScanner.MaxTests),
            () => tests[^1].Name.ShouldBe($"MyTests.Case{FailedTestScanner.MaxTests - 1}"));
    }
}
