using System.Globalization;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The id of a description item triage listed: <c>D1</c> for the first item of the claim's list, up to
/// <c>D</c><see cref="MaxNumber"/>, matching the implement verdict schema's <c>^D[1-8]$</c>.
/// </summary>
public readonly record struct DescriptionItemId
{
    public const int MaxNumber = 8;
    private const char Prefix = 'D';

    private DescriptionItemId(int number)
    {
        Number = number;
    }

    /// <summary>The item's 1-based position in the claim's list.</summary>
    public int Number { get; }

    /// <summary>Returns the id of the item at 1-based <paramref name="number"/>, or <see langword="null"/> when it is out of range.</summary>
    public static DescriptionItemId? For(int number) =>
        number is >= 1 and <= MaxNumber ? new DescriptionItemId(number) : null;

    /// <summary>Returns the id <paramref name="text"/> names, or <see langword="null"/> when it is not <c>D1</c> to <c>D8</c>.</summary>
    public static DescriptionItemId? TryParse(string? text) =>
        text is { Length: 2 } && text[0] == Prefix && text[1] is >= '1' and <= '8'
            ? new DescriptionItemId(text[1] - '0')
            : null;

    public override string ToString() => Prefix + Number.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A run's answer to one description item, scrubbed and held to the length limit by <see cref="PullRequestDescription"/>.</summary>
public sealed record DescriptionItemAnswer(DescriptionItemId Id, string Text);
