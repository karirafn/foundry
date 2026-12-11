using System.Reflection;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared.Infrastructure;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.Repositories.Claims;

/// <summary>
/// Re-derives the Namespace Claims of every GitHub account once per process, so claims stored by an earlier
/// derivation correct themselves without an operator action. An account that could not derive is retried
/// every hour until it has; after that a tick makes no provider call.
/// </summary>
internal sealed class GitHubClaimSweepService : PeriodicBackgroundService
{
    private const string DocGenerationEntryAssemblyName = "GetDocument.Insider";

    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<GitHubClaimSweepService> _logger;
    private readonly HashSet<CredentialId> _derived = [];

    public GitHubClaimSweepService(
        IServiceScopeFactory scopeFactory,
        ILogger<GitHubClaimSweepService> logger) : base(logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override TimeSpan TickInterval => SweepInterval;

    protected override bool RunTickOnStartup => true;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // The build-time OpenAPI doc generation tool runs the app with no database to read accounts from.
        Assembly.GetEntryAssembly()?.GetName().Name == DocGenerationEntryAssemblyName
            ? Task.CompletedTask
            : base.ExecuteAsync(stoppingToken);

    protected override Task TickAsync(CancellationToken cancellationToken) => SweepAsync(cancellationToken);

    internal async Task SweepAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<CredentialId> accountIds;

        await using (AsyncServiceScope scope = _scopeFactory.CreateAsyncScope())
        {
            accountIds = await scope.ServiceProvider.GetRequiredService<ClaimRecheck>()
                .FindGitHubAccountIdsAsync(cancellationToken);
        }

        foreach (CredentialId accountId in accountIds.Where(id => !_derived.Contains(id)))
        {
            if (await RederiveAsync(accountId, cancellationToken))
            {
                _derived.Add(accountId);
            }
        }
    }

    private async Task<bool> RederiveAsync(CredentialId accountId, CancellationToken cancellationToken)
    {
        // A fresh scope per account keeps one account's failed save from leaking tracked changes into the next.
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();

        try
        {
            return await scope.ServiceProvider.GetRequiredService<ClaimRecheck>()
                .RederiveAccountAsync(accountId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // One account's failure must not stop the sweep; the next tick retries it.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(
                ex,
                "Claim sweep of account {CredentialId} failed; the next tick retries it.",
                accountId.Value);
            return false;
        }
    }
}
