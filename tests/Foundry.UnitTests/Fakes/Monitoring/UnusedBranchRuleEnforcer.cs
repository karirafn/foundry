using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.Providers;

using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.UnitTests.Fakes.Monitoring;

/// <summary>
/// A <see cref="BranchRuleEnforcer"/> for tests whose repositories never owe a branch-rules write: any provider
/// call or evaluation it would make throws, so an unexpected write fails the test.
/// </summary>
internal static class UnusedBranchRuleEnforcer
{
    public static BranchRuleEnforcer Create() =>
        new(
            new ThrowingEvaluator(),
            new ThrowingProviderFactory(),
            new FixedCredentialResolver(null),
            NullLogger<BranchRuleEnforcer>.Instance);

    private sealed class ThrowingEvaluator : IRepositoryEligibilityEvaluator
    {
        public Task EvaluateFullyAndStoreAsync(MonitoredRepository repo, DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No branch-rules write was expected.");

        public Task EvaluateBranchRulesAndStoreAsync(MonitoredRepository repo, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No branch-rules write was expected.");
    }

    private sealed class ThrowingProviderFactory : IIssueProviderFactory
    {
        public IIssueProvider CreateProvider(Credential credential, string token) =>
            throw new InvalidOperationException("No branch-rules write was expected.");
    }
}
