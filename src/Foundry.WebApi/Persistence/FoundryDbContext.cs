using Foundry.Modules.Credentials.Infrastructure.Configurations;
using Foundry.Modules.Improvement.Infrastructure.Configurations;
using Foundry.Modules.Issues.Infrastructure;
using Foundry.Modules.Issues.Infrastructure.Configurations;
using Foundry.Modules.Monitoring.Features.ReviewConflict;
using Foundry.Modules.Monitoring.Infrastructure.Configurations;
using Foundry.Modules.Settings.Infrastructure.Configurations;
using Foundry.Modules.Workers.Infrastructure.Configurations;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;

using CredentialsInfrastructure = Foundry.Modules.Credentials.Infrastructure.Configurations;
using DataProtectionProviderFactory = Microsoft.AspNetCore.DataProtection.DataProtectionProvider;

namespace Foundry.WebApi.Persistence;

public sealed class FoundryDbContext(
    DbContextOptions<FoundryDbContext> options,
    IDataProtectionProvider? dataProtectionProvider = null,
    ILoggerFactory? loggerFactory = null) : DbContext(options)
{
    // Shared default provider: created once per process when no provider is injected.
    // Using a static ensures all contexts without an explicit provider share the same key ring,
    // so a model cached under one context can be reused by another default context.
    private static readonly IDataProtectionProvider SharedDefaultProvider =
        DataProtectionProviderFactory.Create("Foundry");

    private readonly IDataProtectionProvider _dataProtectionProvider =
        dataProtectionProvider ?? SharedDefaultProvider;

    // Exposed as internal so FoundryDbContextModelCacheKeyFactory can read them for cache-key computation.
    internal IDataProtectionProvider DataProtectionProvider => _dataProtectionProvider;

    internal ILoggerFactory? ContextLoggerFactory => loggerFactory;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, FoundryDbContextModelCacheKeyFactory>();

        // Registered on the context itself rather than by the host, so no context a caller builds can add an issue
        // without its step transition row.
        optionsBuilder.AddInterceptors(IssueStepTransitionInterceptor.Instance);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IssueConfiguration).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WorkerRunConfiguration).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SuggestionConfiguration).Assembly);

        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new ProcessedEventConfiguration());

        ILogger<CredentialsInfrastructure.ApiKeyCredentialConverter>? credentialsConverterLogger =
            loggerFactory?.CreateLogger<CredentialsInfrastructure.ApiKeyCredentialConverter>();

        modelBuilder.ApplyConfiguration(new MonitoredRepositoryConfiguration(_dataProtectionProvider));
        modelBuilder.ApplyConfiguration(new CredentialConfiguration(_dataProtectionProvider));
        modelBuilder.ApplyConfiguration(new CredentialNamespaceConfiguration());
        modelBuilder.ApplyConfiguration(new PendingRebaseConfiguration());
        modelBuilder.ApplyConfiguration(new PendingMergeConfiguration());
        modelBuilder.ApplyConfiguration(new PendingMarkReadyConfiguration());
        modelBuilder.ApplyConfiguration(new ReviewConflictCheckConfiguration());
        modelBuilder.ApplyConfiguration(new IssueWatchConfiguration());
        modelBuilder.ApplyConfiguration(new PostedCommentConfiguration());
        modelBuilder.ApplyConfiguration(new MissedWebhookChangeConfiguration());
        modelBuilder.ApplyConfiguration(new PackageSourceConfiguration(_dataProtectionProvider));
        modelBuilder.ApplyConfiguration(new PackageSourceProbeConfiguration());

        modelBuilder.ApplyConfiguration(new GlobalSettingsConfiguration());

        modelBuilder.ApplyConfiguration(
            new ClaudeAccountConfiguration(_dataProtectionProvider, credentialsConverterLogger));
    }
}
