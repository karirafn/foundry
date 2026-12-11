using System.Net;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.IntegrationTests.Modules.Monitoring.Endpoints.CreateAccountTests;

using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Accounts;
using Foundry.Modules.Monitoring.Features.Accounts.Tokens;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Shared;

using Microsoft.Extensions.DependencyInjection;

namespace Foundry.IntegrationTests.Modules.Monitoring.Endpoints.UpdateAccountTests;

/// <summary>
/// Always returns a valid token response with AccountName "test-user".
/// </summary>
internal sealed class StubValidateTokenHandler : IQueryHandler<ValidateToken.Query, ValidateToken.Response>
{
    public Task<Result<ValidateToken.Response>> HandleAsync(
        ValidateToken.Query query,
        CancellationToken cancellationToken)
    {
        ValidateToken.Response response = new(
            Kind: ValidateToken.Kinds.Authenticated,
            AccountName: "test-user",
            MissingScopes: [],
            DetectedProvider: null,
                Expiry: new TokenExpiry.NotChecked(),
                TokenExpiry: new TokenExpirySummary("notChecked", null),
                WrongKind: null,
                NotAllowed: [],
                BroadReach: []);
        return Task.FromResult(Result<ValidateToken.Response>.Ok(response));
    }
}

/// <summary>
/// Assigns a fixed eligibility to each repo by slug, then no-ops for unknown slugs.
/// </summary>
internal sealed class AssignedEligibilityEvaluator(
    Dictionary<string, RepositoryEligibility> assignments) : IRepositoryEligibilityEvaluator
{
    public Task EvaluateFullyAndStoreAsync(
        MonitoredRepository repo,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (assignments.TryGetValue(repo.Slug.FullPath, out RepositoryEligibility? eligibility))
        {
            repo.SetEligibility(eligibility);
        }

        return Task.CompletedTask;
    }

    public Task EvaluateBranchRulesAndStoreAsync(
        MonitoredRepository repo,
        CancellationToken cancellationToken)
    {
        if (assignments.TryGetValue(repo.Slug.FullPath, out RepositoryEligibility? eligibility))
        {
            repo.SetEligibility(eligibility);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Sets every repo to Unreachable, regardless of namespace coverage.
/// Used for the transient-failure edge case to simulate the real evaluator behaviour
/// when the provider is unavailable.
/// </summary>
internal sealed class UnreachableEligibilityEvaluator : IRepositoryEligibilityEvaluator
{
    public Task EvaluateFullyAndStoreAsync(
        MonitoredRepository repo,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        repo.SetEligibility(new RepositoryEligibility.Unreachable());
        return Task.CompletedTask;
    }

    public Task EvaluateBranchRulesAndStoreAsync(
        MonitoredRepository repo,
        CancellationToken cancellationToken)
    {
        repo.SetEligibility(new RepositoryEligibility.Unreachable());
        return Task.CompletedTask;
    }
}
