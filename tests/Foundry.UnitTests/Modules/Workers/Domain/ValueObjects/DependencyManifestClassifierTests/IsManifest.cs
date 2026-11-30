using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.DependencyManifestClassifierTests;

public sealed class IsManifest
{
    [Theory]
    [InlineData("App.csproj")]
    [InlineData("Lib.fsproj")]
    [InlineData("Legacy.vbproj")]
    [InlineData("Directory.Build.props")]
    [InlineData("Directory.Packages.props")]
    [InlineData("Directory.Build.targets")]
    [InlineData("nuget.config")]
    [InlineData("global.json")]
    [InlineData("packages.lock.json")]
    [InlineData("packages.config")]
    [InlineData("package.json")]
    [InlineData("package-lock.json")]
    [InlineData("pnpm-lock.yaml")]
    [InlineData("pnpm-workspace.yaml")]
    [InlineData("yarn.lock")]
    [InlineData("bun.lock")]
    public void WhenTheFileNameIsADependencyManifest_ReturnsTrue(string path)
    {
        // Act / Assert
        DependencyManifestClassifier.IsManifest(path).ShouldBeTrue();
    }

    [Theory]
    [InlineData("App.CSPROJ")]
    [InlineData("NuGet.Config")]
    [InlineData("Package.JSON")]
    [InlineData("Directory.Packages.Props")]
    public void WhenTheFileNameDiffersOnlyInCase_ReturnsTrue(string path)
    {
        // Act / Assert
        DependencyManifestClassifier.IsManifest(path).ShouldBeTrue();
    }

    [Theory]
    [InlineData("src/Modules/Workers/Foundry.Modules.Workers.csproj")]
    [InlineData("src/foundry-web/package-lock.json")]
    [InlineData("\"src/My App/My App.csproj\"")]
    public void WhenAManifestIsNested_ReturnsTrue(string path)
    {
        // Act / Assert
        DependencyManifestClassifier.IsManifest(path).ShouldBeTrue();
    }

    [Theory]
    [InlineData("src/Foo.cs")]
    [InlineData("src/package.json.md")]
    [InlineData("docs/csproj/readme.md")]
    [InlineData("src/my-package.json")]
    public void WhenTheFileNameIsNoManifest_ReturnsFalse(string path)
    {
        // Act / Assert
        DependencyManifestClassifier.IsManifest(path).ShouldBeFalse();
    }

    [Fact]
    public void WhenAnyChangedPathIsAManifest_ContainsAManifest()
    {
        // Arrange
        ClassifiedPath[] paths =
        [
            ClassifiedPath.Of(new ChangedPath(ChangeStatus.Modified, "src/Foo.cs")),
            ClassifiedPath.Of(new ChangedPath(ChangeStatus.Deleted, "src/Foo/Foo.csproj")),
        ];

        // Act / Assert
        DependencyManifestClassifier.ContainsManifest(paths).ShouldBeTrue();
    }

    [Fact]
    public void WhenNoChangedPathIsAManifest_ContainsNoManifest()
    {
        // Arrange
        ClassifiedPath[] paths = [ClassifiedPath.Of(new ChangedPath(ChangeStatus.Modified, "src/Foo.cs"))];

        // Act / Assert
        DependencyManifestClassifier.ContainsManifest(paths).ShouldBeFalse();
    }
}
