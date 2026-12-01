using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>The role's estimate of how much a suggestion helps, from 1 to 5. Ranking and the intake cut-off use it.</summary>
internal readonly record struct Benefit
{
    public const int Min = 1;
    public const int Max = 5;

    private Benefit(int value)
    {
        Value = value;
    }

    public int Value { get; }

    public static Result<Benefit> Create(int value) =>
        value is < Min or > Max
            ? Result<Benefit>.Fail(new Error("Improvement.InvalidBenefit", $"Benefit must be {Min} to {Max}, got {value}."))
            : Result<Benefit>.Ok(new Benefit(value));

    public static Benefit FromStored(int value) => new(value);
}
