using System.Text.Json;

using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Foundry.Modules.Workers.Infrastructure.Configurations;

/// <summary>Stores each list of a run's language loads as a JSON array of names.</summary>
internal static class LanguageLoadsValueConverters
{
    // For an optional column: EF stores null without calling the converter, so the lambdas never see null.
    internal static readonly ValueConverter<IReadOnlyList<string>?, string> OptionalNamesConverter = new(
        names => JsonSerializer.Serialize(names!, JsonSerializerOptions.Default),
        json => TryDeserialize(json));

    internal static readonly ValueComparer<IReadOnlyList<string>?> OptionalNamesComparer = new(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        names => names == null ? 0 : names.Aggregate(0, (hash, name) => HashCode.Combine(hash, name)),
        names => names == null ? null : names.ToList());

    // A stored value that no longer reads as a list of names (edited by hand) reads as unknown rather than failing the
    // query; LanguageLoads then reads as unknown too.
    private static List<string>? TryDeserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, JsonSerializerOptions.Default) is { } names
                && names.TrueForAll(name => name is not null)
                    ? names
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
