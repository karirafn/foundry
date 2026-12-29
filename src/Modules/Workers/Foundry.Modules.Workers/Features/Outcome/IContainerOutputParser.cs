using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Outcome;

internal interface IContainerOutputParser
{
    ContainerOutputParseResult Parse(string? log);

    /// <summary>
    /// Summarises the log's result events: text, subtype and error flag come from the last one; duration and turns are
    /// summed over all of them; cost and tokens come together from one event.
    /// </summary>
    RunResultSummary? ParseRunResultSummary(string? log);

    /// <summary>
    /// Returns the <c>structured_output</c> object of the newest result event that carries one: the role's verdict
    /// (ADR 0094), unvalidated. Newer result events without one are skipped. <see langword="null"/> when no result
    /// event carries an object, or when the last result event has <c>is_error: true</c>.
    /// </summary>
    JsonObject? ParseStructuredOutput(string? log);

    /// <summary>
    /// Returns the toolchain the container reported on its <c>FOUNDRY_TOOLCHAIN</c> line (ADR 0109), or
    /// <see langword="null"/> unless the log holds exactly one valid line. Reads the whole log, not its tail: the line is
    /// written at startup, so a long run's tail no longer holds it.
    /// </summary>
    Toolchain? ParseToolchain(string? fullLog);

    /// <summary>
    /// Returns the language loads the container reported on its <c>FOUNDRY_LANGUAGE_RULES</c> line, or
    /// <see langword="null"/> (unknown) unless the log holds exactly one valid line. Reads the whole log: the line is
    /// written to stderr after <c>claude</c> exits, so it is not guaranteed to sit in the parsed tail.
    /// </summary>
    LanguageLoads? ParseLanguageRules(string? fullLog);

    /// <summary>
    /// Returns what the last <c>FOUNDRY_CLAUDE_SIGNALED</c> line in <paramref name="log"/> reported, or
    /// <see langword="null"/> when no line is well formed.
    /// </summary>
    ClaudeSignaled? ParseClaudeSignaled(string? log);

    /// <summary>
    /// Whether <paramref name="containerOutput"/> holds the <c>FOUNDRY_ENTRYPOINT_END</c> line the entrypoint writes
    /// whenever it ends by itself.
    /// </summary>
    bool HasEntrypointEnd(string? containerOutput);

    /// <summary>
    /// The plan usage the first and the last <c>rate_limit_event</c> in <paramref name="fullLog"/> reported;
    /// <see langword="null"/> when no event reported it. Reads the whole log, not its tail: a long run's tail no longer
    /// holds its first event.
    /// </summary>
    RunPlanUsage? ParsePlanUsage(string? fullLog);
}
