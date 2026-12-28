using Foundry.Shared;

namespace Foundry.UnitTests.Fakes.Workers;

/// <summary>Commit SHAs for prompt tests that need a run's recorded base.</summary>
internal static class CommitShaFixtures
{
    public static readonly CommitSha DefaultBranchHead = CommitSha.From("0123456789abcdef0123456789abcdef01234567");
}
