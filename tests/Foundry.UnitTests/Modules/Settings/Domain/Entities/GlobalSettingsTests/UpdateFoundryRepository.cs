using Foundry.Modules.Settings.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Settings.Domain.Entities.GlobalSettingsTests;

public sealed class UpdateFoundryRepository
{
    private static readonly Guid RepositoryId = Guid.Parse("6f1c2a0e-3b7d-4c55-9a51-2d8e7f0b1c33");

    [Fact]
    public void WhenCreated_NoFoundryRepositoryIsSet()
    {
        // Arrange & Act
        GlobalSettings settings = GlobalSettings.Create();

        // Assert
        settings.FoundryRepositoryId.ShouldBeNull();
    }

    [Fact]
    public void WhenSet_ReturnsTrueAndStoresIt()
    {
        // Arrange
        GlobalSettings settings = GlobalSettings.Create();

        // Act
        bool changed = settings.UpdateFoundryRepository(RepositoryId);

        // Assert
        changed.ShouldBeTrue();
        settings.FoundryRepositoryId.ShouldBe(RepositoryId);
    }

    [Fact]
    public void WhenCleared_ReturnsTrueAndClearsIt()
    {
        // Arrange
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateFoundryRepository(RepositoryId);

        // Act
        bool changed = settings.UpdateFoundryRepository(null);

        // Assert
        changed.ShouldBeTrue();
        settings.FoundryRepositoryId.ShouldBeNull();
    }

    [Fact]
    public void WhenUnchanged_ReturnsFalseAndDoesNotBumpUpdatedAt()
    {
        // Arrange
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateFoundryRepository(RepositoryId);
        DateTimeOffset originalUpdatedAt = settings.UpdatedAt;

        // Act
        bool changed = settings.UpdateFoundryRepository(RepositoryId);

        // Assert
        changed.ShouldBeFalse();
        settings.UpdatedAt.ShouldBe(originalUpdatedAt);
    }
}
