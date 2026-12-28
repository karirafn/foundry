using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.UnitTests.Modules.Workers.Features.Restores.RevertedFileRestorerTests;

internal static class RestoreFixtures
{
    public const string Branch = "feat/42-add-font";

    public const string Head = "4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9";

    public const string NewHead = "9a0f1e2d3c4b5a69788796a5b4c3d2e1f0a9b5c1";

    public static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    public static readonly RevertedFileRestoreFile Font = new(
        "fonts/Archivo latin.woff2",
        "5555555555555555555555555555555555555555",
        new string('a', 64),
        RevertedFileRestoreFile.RegularMode,
        restoredBlobId: null);

    public static readonly RevertedFileRestoreFile Logo = new(
        "img/logo.png",
        "6666666666666666666666666666666666666666",
        new string('b', 64),
        RevertedFileRestoreFile.ExecutableMode,
        "7777777777777777777777777777777777777777");
}
