using System.Text.Json.Serialization;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// Triage's judgment of whether an issue's implement run owes before/after screenshots in its pull request. A missing
/// judgment reads as <see cref="None"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScreenshotRequirement>))]
public enum ScreenshotRequirement
{
    [JsonStringEnumMemberName("none")]
    None,

    [JsonStringEnumMemberName("required")]
    Required,
}
