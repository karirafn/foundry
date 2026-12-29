namespace Foundry.Modules.Workers.Features.ContainerSpec;

/// <summary>When <see cref="SystemPromptBuilder"/> includes a section in a worker's system prompt.</summary>
internal enum PromptSectionCondition
{
    /// <summary>Every run.</summary>
    Always,

    /// <summary>The worker image's recorded toolchain has <c>csharp-ls</c>; an image with no recorded toolchain has none.</summary>
    DotnetImage,

    /// <summary>The worker image's recorded toolchain has <c>docker</c>; an image with no recorded toolchain has none.</summary>
    DockerImage,

    /// <summary>
    /// The worker image's recorded toolchain has both <c>chromium</c> and <c>playwright-core</c>; an image with no
    /// recorded toolchain has neither. Restricted runs, which cannot execute code, never get it.
    /// </summary>
    BrowserRenderingImage,

    /// <summary>
    /// The worker image's recorded toolchain has both <c>chromium</c> and <c>playwright-core</c>, the dispatch's
    /// screenshot requirement is <c>required</c>, and the run kind is fresh, continuation, input_resume, review_fix or
    /// findings_fix. Restricted runs never get it.
    /// </summary>
    ScreenshotsRequired,

    /// <summary>The claim carries at least one description item from triage. Restricted runs never get it.</summary>
    DescriptionItemsListed,

    /// <summary>
    /// The issue body lists acceptance criteria and the run works on the issue: not a revision for failing checks or a
    /// rebase conflict. Restricted runs never get it.
    /// </summary>
    CriteriaListed,

    /// <summary>The repository's Checks Source is Foundry: its plan offers no branch rules (ADR 0146).</summary>
    ChecksRunByFoundry,

    /// <summary>A fresh run on a new branch.</summary>
    Fresh,

    /// <summary>A run continuing an interrupted one on its existing branch.</summary>
    Continuation,

    /// <summary>A revision run addressing review feedback or failing checks on an existing pull request.</summary>
    Revision,

    /// <summary>A revision run resolving a conflict from Foundry's rebase of the branch.</summary>
    RebaseConflict,

    /// <summary>The issue has a clarification log: earlier runs asked a person questions (ADR 0096).</summary>
    Clarifications,
}

/// <summary>A system-prompt section Foundry adds to the worker prompt, as shown on the dashboard's role cards.</summary>
internal sealed record PromptSectionDescriptor(string Key, string Title, PromptSectionCondition Condition, string Content);
