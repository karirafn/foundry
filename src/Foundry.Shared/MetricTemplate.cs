namespace Foundry.Shared;

/// <summary>
/// The one definition text a family of metric figures shares. A keyed family's figures differ only in their last id
/// segment, the key: the family is named by the id with the key replaced by <c>*</c>, and its template holds
/// <see cref="KeyPlaceholder"/> where the key goes. A single figure is its own family, with an empty key and its whole
/// definition as template.
/// </summary>
public static class MetricTemplate
{
    public const string KeyPlaceholder = "{key}";

    public static string Render(string template, string key) =>
        template.Replace(KeyPlaceholder, key, StringComparison.Ordinal);

    public static string FamilyOf(string familyPrefix) => $"{familyPrefix}.*";

    public static string IdOf(string familyPrefix, string key) => $"{familyPrefix}.{key}";
}
