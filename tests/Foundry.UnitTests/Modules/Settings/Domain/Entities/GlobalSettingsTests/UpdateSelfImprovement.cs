using Foundry.Modules.Settings.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Settings.Domain.Entities.GlobalSettingsTests;

public sealed class UpdateSelfImprovement
{
    [Fact]
    public void WhenCreated_SelfImprovementIsOn()
    {
        // Arrange & Act
        GlobalSettings settings = GlobalSettings.Create();

        // Assert
        settings.SelfImprovementEnabled.ShouldBeTrue();
    }

    [Fact]
    public void WhenTurnedOff_ReturnsTrueAndStoresIt()
    {
        // Arrange
        GlobalSettings settings = GlobalSettings.Create();

        // Act
        bool changed = settings.UpdateSelfImprovement(false);

        // Assert
        changed.ShouldBeTrue();
        settings.SelfImprovementEnabled.ShouldBeFalse();
    }

    [Fact]
    public void WhenUnchanged_ReturnsFalseAndDoesNotBumpUpdatedAt()
    {
        // Arrange
        GlobalSettings settings = GlobalSettings.Create();
        DateTimeOffset originalUpdatedAt = settings.UpdatedAt;

        // Act
        bool changed = settings.UpdateSelfImprovement(true);

        // Assert
        changed.ShouldBeFalse();
        settings.UpdatedAt.ShouldBe(originalUpdatedAt);
    }
}
