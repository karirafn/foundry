using Foundry.Modules.Monitoring.Features.Merge;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Merge.AgentFilesTests;

public sealed class IsAgentFile
{
    [Theory]
    [InlineData("CLAUDE.md")]
    [InlineData("src/Modules/CLAUDE.md")]
    [InlineData("claude.MD")]
    public void WhenNamedClaudeMd_IsAnAgentFile(string path) =>
        AgentFiles.IsAgentFile(path).ShouldBeTrue();

    [Theory]
    [InlineData("CLAUDE.local.md")]
    [InlineData("src/web/CLAUDE.local.md")]
    [InlineData("Claude.Local.MD")]
    public void WhenNamedClaudeLocalMd_IsAnAgentFile(string path) =>
        AgentFiles.IsAgentFile(path).ShouldBeTrue();

    [Theory]
    [InlineData("AGENTS.md")]
    [InlineData("packages/api/AGENTS.md")]
    [InlineData("agents.md")]
    public void WhenNamedAgentsMd_IsAnAgentFile(string path) =>
        AgentFiles.IsAgentFile(path).ShouldBeTrue();

    [Theory]
    [InlineData(".mcp.json")]
    [InlineData("tools/.mcp.json")]
    [InlineData(".MCP.JSON")]
    public void WhenNamedMcpJson_IsAnAgentFile(string path) =>
        AgentFiles.IsAgentFile(path).ShouldBeTrue();

    [Theory]
    [InlineData(".claude/settings.json")]
    [InlineData(".claude/CLAUDE.md")]
    [InlineData(".claude/rules/testing.md")]
    [InlineData("src/web/.claude/skills/deploy/SKILL.md")]
    [InlineData(".Claude/Agents/reviewer.md")]
    public void WhenUnderAClaudeDirectory_IsAnAgentFile(string path) =>
        AgentFiles.IsAgentFile(path).ShouldBeTrue();

    [Theory]
    [InlineData("docs/CLAUDE.md.txt")]
    [InlineData("docs/claude/notes.md")]
    [InlineData("src/.claudeignore")]
    [InlineData(".claude")]
    [InlineData("docs/.claude")]
    [InlineData("my.claude/settings.json")]
    [InlineData("MYCLAUDE.md")]
    [InlineData("AGENTS.md.bak")]
    [InlineData("config/mcp.json")]
    [InlineData("README.md")]
    [InlineData("")]
    public void WhenNoRuleMatches_IsNotAnAgentFile(string path) =>
        AgentFiles.IsAgentFile(path).ShouldBeFalse();
}
