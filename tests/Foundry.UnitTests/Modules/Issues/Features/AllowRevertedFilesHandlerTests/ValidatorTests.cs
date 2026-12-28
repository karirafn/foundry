using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Features.RevertedFiles;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.AllowRevertedFilesHandlerTests;

public sealed class ValidatorTests
{
    private const string Head = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private static Result Validate(IReadOnlyList<string> paths, string headSha) =>
        new AllowRevertedFiles.Validator().Validate(new AllowRevertedFiles.Command(IssueId.New(), paths, headSha));

    [Fact]
    public void WhenPathsAndHeadAreGiven_Passes() =>
        Validate(["docs/logo.png"], Head).ShouldBeOfType<Result.Success>();

    [Fact]
    public void WhenNoPathIsGiven_FailsPathsRequired() =>
        Validate([], Head).ShouldBeOfType<Result.Failure>().Error.Code.ShouldBe(AllowRevertedFiles.PathsRequiredCode);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void WhenNoHeadIsGiven_FailsHeadShaRequired(string headSha) =>
        Validate(["docs/logo.png"], headSha).ShouldBeOfType<Result.Failure>().Error.Code.ShouldBe(AllowRevertedFiles.HeadShaRequiredCode);
}
