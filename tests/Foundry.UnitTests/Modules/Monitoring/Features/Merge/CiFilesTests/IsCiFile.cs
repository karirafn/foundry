using Foundry.Modules.Monitoring.Features.Merge;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Merge.CiFilesTests;

public sealed class IsCiFile
{
    [Theory]
    [InlineData(".github/workflows/ci.yml")]
    [InlineData(".github/workflows/README.md")]
    [InlineData(".github/workflows/nested/deploy.yaml")]
    [InlineData(".GitHub/Workflows/CI.YML")]
    public void WhenUnderGitHubWorkflows_IsACiFile(string path) =>
        CiFiles.IsCiFile(path).ShouldBeTrue();

    [Theory]
    [InlineData(".github/actions/setup/action.yml")]
    [InlineData(".github/actions/setup/run.sh")]
    [InlineData(".GITHUB/ACTIONS/x.js")]
    public void WhenUnderGitHubActions_IsACiFile(string path) =>
        CiFiles.IsCiFile(path).ShouldBeTrue();

    [Theory]
    [InlineData("action.yml")]
    [InlineData("action.yaml")]
    [InlineData("tools/release/action.yml")]
    [InlineData("tools/release/ACTION.YAML")]
    public void WhenNamedActionYml_IsACiFile(string path) =>
        CiFiles.IsCiFile(path).ShouldBeTrue();

    [Theory]
    [InlineData(".gitlab-ci.yml")]
    [InlineData("ci/.gitlab-ci.yml")]
    [InlineData("deploy.gitlab-ci.yml")]
    [InlineData("templates/build.gitlab-ci.yml")]
    [InlineData(".GITLAB-CI.YML")]
    public void WhenNamedOrEndingInGitLabCiYml_IsACiFile(string path) =>
        CiFiles.IsCiFile(path).ShouldBeTrue();

    [Theory]
    [InlineData(".gitlab/ci/build.yml")]
    [InlineData(".gitlab/ci/jobs/test.yml")]
    [InlineData(".GitLab/CI/build.yml")]
    public void WhenUnderGitLabCi_IsACiFile(string path) =>
        CiFiles.IsCiFile(path).ShouldBeTrue();

    [Theory]
    [InlineData(".foundry/checks.sh")]
    [InlineData(".Foundry/Checks.SH")]
    public void WhenTheChecksScript_IsACiFile(string path) =>
        CiFiles.IsCiFile(path).ShouldBeTrue();

    [Theory]
    [InlineData("src/Program.cs")]
    [InlineData("README.md")]
    [InlineData(".github/CODEOWNERS")]
    [InlineData(".github/dependabot.yml")]
    [InlineData("docs/.github/workflows/ci.yml")]
    [InlineData("my.github/workflows/ci.yml")]
    [InlineData(".gitlab/issue_templates/bug.md")]
    [InlineData("docs/.gitlab/ci/build.yml")]
    [InlineData("action.yml.bak")]
    [InlineData("myaction.yml")]
    [InlineData(".gitlab-ci.yml.orig")]
    [InlineData("gitlab-ci.yml")]
    [InlineData("scripts/checks.sh")]
    [InlineData("sub/.foundry/checks.sh")]
    [InlineData(".foundry/other.sh")]
    [InlineData("")]
    public void WhenNoRuleMatches_IsNotACiFile(string path) =>
        CiFiles.IsCiFile(path).ShouldBeFalse();
}
