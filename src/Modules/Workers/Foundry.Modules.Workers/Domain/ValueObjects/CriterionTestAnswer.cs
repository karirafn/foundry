using System.Globalization;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The id of an issue's acceptance criterion as an implement run answers it: <c>AC1</c> for the first criterion
/// <see cref="AcceptanceCriteria.Extract"/> finds, up to <c>AC</c><see cref="MaxNumber"/>, matching the implement verdict
/// schema's <c>^AC([1-9]|[1-3][0-9]|40)$</c>.
/// </summary>
public readonly record struct CriterionId
{
    public const int MaxNumber = 40;

    private CriterionId(int number)
    {
        Number = number;
    }

    /// <summary>The criterion's 1-based position in the issue's list.</summary>
    public int Number { get; }

    /// <summary>Returns the id of the criterion at 1-based <paramref name="number"/>, or <see langword="null"/> when it is out of range.</summary>
    public static CriterionId? For(int number) =>
        number is >= 1 and <= MaxNumber ? new CriterionId(number) : null;

    /// <summary>Returns the id <paramref name="text"/> names, or <see langword="null"/> when it is not <c>AC1</c> to <c>AC40</c>.</summary>
    public static CriterionId? TryParse(string? text)
    {
        if (text is not { Length: 3 or 4 }
            || !text.StartsWith(AcceptanceCriterion.IdPrefix, StringComparison.Ordinal)
            || text[AcceptanceCriterion.IdPrefix.Length] is < '1' or > '9'
            || text.AsSpan(AcceptanceCriterion.IdPrefix.Length).ContainsAnyExceptInRange('0', '9'))
        {
            return null;
        }

        return For(int.Parse(text.AsSpan(AcceptanceCriterion.IdPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture));
    }

    public override string ToString() => AcceptanceCriterion.IdPrefix + Number.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A test a run named as covering a criterion: its file, relative to the repository root, and its name.</summary>
public sealed record CriterionTest(string File, string Name);

/// <summary>
/// A run's answer for one acceptance criterion, scrubbed and held to the limits by <see cref="PullRequestDescription"/>:
/// the tests that cover it, or, when it names none, why no test does. It always holds one of the two.
/// </summary>
public sealed record CriterionTestAnswer
{
    public CriterionTestAnswer(CriterionId id, IReadOnlyList<CriterionTest> tests, string? noTest)
    {
        ArgumentNullException.ThrowIfNull(tests);

        if (tests.Count == 0 && string.IsNullOrWhiteSpace(noTest))
        {
            throw new ArgumentException("An answer names a test or says why there is none.", nameof(noTest));
        }

        Id = id;
        Tests = tests;
        NoTest = noTest;
    }

    public CriterionId Id { get; }

    public IReadOnlyList<CriterionTest> Tests { get; }

    /// <summary>Why no test covers the criterion; never blank when <see cref="Tests"/> is empty.</summary>
    public string? NoTest { get; }

    public bool Equals(CriterionTestAnswer? other) =>
        other is not null && Id == other.Id && NoTest == other.NoTest && Tests.SequenceEqual(other.Tests);

    public override int GetHashCode() => HashCode.Combine(Id, NoTest, Tests.Count);
}
