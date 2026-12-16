using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Modules.Settings.Contracts;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

internal static class WorkerSettingsBuilder
{
    private static readonly string[] BaseDenyList =
    [
        "Bash(git push --force:*)",
        "Bash(git push * main)",
        "Bash(git push * master)",
        "Bash(npm publish:*)",
        "Bash(npx -y:*)",
        "Bash(git branch -D:*)",
        "Bash(git branch -d:*)",
        "Bash(git push --delete:*)",
        "Bash(git push * HEAD:*)",
        "Bash(git push * :*)",
        // ADR 0101: the branch catches up only by rebase; a merge commit leaves a rebase-only repository's pull request unmergeable.
        "Bash(git merge:*)",
        "Bash(git pull:*)",
        // ADR 0100: no worker holds a provider credential, so a fetch cannot succeed; origin/HEAD is already the default-branch head Prepare recorded.
        "Bash(git fetch:*)",
    ];

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <param name="claudeCode">The Claude Code policy applied to every worker.</param>
    /// <param name="model">The run's model setting; empty leaves the model unset so the CLI's account default applies.</param>
    /// <param name="effort">The run's effort level; empty leaves <c>effortLevel</c> unset so the model's default applies.</param>
    public static string Build(ClaudeCodeSettingsSnapshot claudeCode, string model, string effort)
    {
        string[] denyRules =
        [
            ..BaseDenyList,
            ..claudeCode.AdditionalDenyRules,
        ];

        SettingsDocument document = new()
        {
            Model = string.IsNullOrWhiteSpace(model) ? null : model.Trim(),
            EffortLevel = string.IsNullOrWhiteSpace(effort) ? null : effort.Trim(),
            Permissions = new() { Deny = denyRules },
            Attribution = new(),
        };

        return JsonSerializer.Serialize(document, SerializerOptions);
    }

    private sealed class SettingsDocument
    {
        public string? Model { get; set; }

        public string? EffortLevel { get; set; }

        public required PermissionsSection Permissions { get; set; }

        public required AttributionSection Attribution { get; set; }
    }

    // A worker never adds AI attribution; managed settings make this unoverridable. The object form is used
    // rather than `"attribution": false` because CLIs before v2.1.281 reject the boolean and skip the whole file.
    private sealed class AttributionSection
    {
        public string Commit { get; } = string.Empty;

        public string Pr { get; } = string.Empty;

        public bool SessionUrl { get; }
    }

    private sealed class PermissionsSection
    {
        public required string[] Deny { get; set; }
    }
}
