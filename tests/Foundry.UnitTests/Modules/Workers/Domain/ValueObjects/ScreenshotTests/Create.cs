using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.ScreenshotTests;

public sealed class Create
{
    [Theory]
    [InlineData("after.png")]
    [InlineData("0-settings-narrow.png")]
    [InlineData("a123456789012345678901234567890123456789012345678901234567890bc.png")]
    public void AnAllowlistedName_IsAScreenshotFile(string name) =>
        ScreenshotFile.TryCreate(name).ShouldNotBeNull().Value.ShouldBe(name);

    [Theory]
    [InlineData("")]
    [InlineData("After.png")]
    [InlineData("-after.png")]
    [InlineData("after.PNG")]
    [InlineData("after.jpg")]
    [InlineData("../after.png")]
    [InlineData("sub/after.png")]
    [InlineData("after png.png")]
    [InlineData("after_1.png")]
    [InlineData("after.png\n")]
    [InlineData("a1234567890123456789012345678901234567890123456789012345678901bc.png")]
    public void ANameOffTheAllowlist_IsNoScreenshotFile(string name) =>
        ScreenshotFile.TryCreate(name).ShouldBeNull();

    [Fact]
    public void ACaptionOf120CodePoints_IsKept() =>
        ScreenshotCaption.TryCreate(new string('é', 119) + "😀").ShouldNotBeNull();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("first line\nsecond line")]
    [InlineData("carriage\rreturn")]
    public void ABlankOrMultiLineCaption_IsNoCaption(string caption) =>
        ScreenshotCaption.TryCreate(caption).ShouldBeNull();

    [Fact]
    public void ACaptionOver120CodePoints_IsNoCaption() =>
        ScreenshotCaption.TryCreate(new string('a', 121)).ShouldBeNull();

    [Theory]
    [InlineData("https://github.com/user-attachments/assets/0c1d2e3f-4a5b-6c7d-8e9f-001122334455")]
    [InlineData("/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png")]
    public void AnHttpsUrlOrAGitLabUploadPath_IsAScreenshotUrl(string url) =>
        ScreenshotUrl.TryCreate(url).ShouldNotBeNull().Value.ShouldBe(url);

    [Theory]
    [InlineData("http://github.com/user-attachments/assets/1")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/-/project/1/uploads/abc/shot.png")]
    [InlineData("https://github.com/a) ![x](https://evil.example/")]
    [InlineData("https://github.com/a<b>")]
    [InlineData("")]
    public void AnyOtherUrl_IsNoScreenshotUrl(string url) =>
        ScreenshotUrl.TryCreate(url).ShouldBeNull();

    [Fact]
    public void ValidEntries_KeepTheFirstOfARepeatedNameInOrderAndDropRuleBreakers()
    {
        // Act
        IReadOnlyList<ListedScreenshot> listed = ListedScreenshot.Valid(
        [
            ("before.png", "Before"),
            ("Bad Name.png", "Dropped"),
            ("after.png", "After"),
            ("before.png", "Repeated"),
            ("empty.png", ""),
            ("multi.png", "one\ntwo"),
        ]);

        // Assert
        listed.Select(entry => (entry.File.Value, entry.Caption.Value)).ShouldBe([("before.png", "Before"), ("after.png", "After")]);
    }
}
