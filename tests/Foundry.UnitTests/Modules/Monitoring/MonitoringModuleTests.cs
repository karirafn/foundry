using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Monitoring;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Merge;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.PackageSources.Probing;
using Foundry.Modules.Monitoring.Features.Webhooks.MissedChanges;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Modules.Monitoring.Infrastructure.GitLab;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring;

public sealed class MonitoringModuleTests
{
    [Fact]
    public void PackageSourceClients_HaveNoResilienceHandler()
    {
        // Arrange
        ServiceCollection services = new();
        services.ConfigureHttpClientDefaults(builder => builder.AddStandardResilienceHandler());
        services.AddMonitoringModule();
        using ServiceProvider provider = services.BuildServiceProvider();

        // Act
        int probeHandlers = AdditionalHandlerCount(provider, PackageSourceProber.HttpClientName);
        int proxyHandlers = AdditionalHandlerCount(provider, nameof(PackageSourceUpstreamClient));

        // Assert
        probeHandlers.ShouldBe(0);
        proxyHandlers.ShouldBe(0);
    }

    private static int AdditionalHandlerCount(IServiceProvider provider, string clientName)
    {
        HttpClientFactoryOptions options = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(clientName);
        HttpMessageHandlerBuilder builder = new RecordingHandlerBuilder(provider) { Name = clientName };
        foreach (Action<HttpMessageHandlerBuilder> action in options.HttpMessageHandlerBuilderActions)
        {
            action(builder);
        }

        return builder.AdditionalHandlers.Count;
    }

    private sealed class RecordingHandlerBuilder(IServiceProvider services) : HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; }

        public override HttpMessageHandler PrimaryHandler { get; set; } = new HttpClientHandler();

        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];

        public override IServiceProvider Services => services;

        public override HttpMessageHandler Build() => PrimaryHandler;
    }

    [Fact]
    public void AddMonitoringModule_RegistersIIssueProviderFactory()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert — can resolve the factory
        using IServiceScope scope = provider.CreateScope();
        IIssueProviderFactory factory = scope.ServiceProvider.GetRequiredService<IIssueProviderFactory>();
        factory.ShouldNotBeNull();
    }

    [Fact]
    public void AddMonitoringModule_RegistersICredentialResolver()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddDbContext<DbContext, FoundryDbContext>(opts =>
            opts.UseSqlite(new SqliteConnectionStringBuilder { DataSource = ":memory:" }.ToString()));

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert
        using IServiceScope scope = provider.CreateScope();
        ICredentialResolver resolver = scope.ServiceProvider.GetRequiredService<ICredentialResolver>();
        resolver.ShouldNotBeNull();
    }

    [Fact]
    public void AddMonitoringModule_RegistersIRepositorySlugQueries()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddDbContext<DbContext, FoundryDbContext>(opts =>
            opts.UseSqlite(new SqliteConnectionStringBuilder { DataSource = ":memory:" }.ToString()));

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert
        using IServiceScope scope = provider.CreateScope();
        IRepositorySlugQueries queries = scope.ServiceProvider.GetRequiredService<IRepositorySlugQueries>();
        queries.ShouldNotBeNull();
    }

    [Fact]
    public void AddMonitoringModule_RegistersIRunPublishingCommandsScoped()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddDbContext<DbContext, FoundryDbContext>(opts =>
            opts.UseSqlite(new SqliteConnectionStringBuilder { DataSource = ":memory:" }.ToString()));

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert
        using IServiceScope scope = provider.CreateScope();
        IRunPublishingCommands commands = scope.ServiceProvider.GetRequiredService<IRunPublishingCommands>();
        commands.ShouldBeSameAs(scope.ServiceProvider.GetRequiredService<IRunPublishingCommands>());
    }

    [Fact]
    public void AddMonitoringModule_RegistersIPostExitProviderQueries()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddDbContext<DbContext, FoundryDbContext>(opts =>
            opts.UseSqlite(new SqliteConnectionStringBuilder { DataSource = ":memory:" }.ToString()));

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert
        using IServiceScope scope = provider.CreateScope();
        IPostExitProviderQueries queries =
            scope.ServiceProvider.GetRequiredService<IPostExitProviderQueries>();
        queries.ShouldNotBeNull();
    }

    [Fact]
    public void AddMonitoringModule_RegistersIIssueBlockerQueries()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddDbContext<DbContext, FoundryDbContext>(opts =>
            opts.UseSqlite(new SqliteConnectionStringBuilder { DataSource = ":memory:" }.ToString()));

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert
        using IServiceScope scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IIssueBlockerQueries>()
            .ShouldBeOfType<PostExitProviderQueries>();
    }

    [Fact]
    public void AddMonitoringModule_RegistersIMergeQueueQueries()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddDbContext<DbContext, FoundryDbContext>(opts =>
            opts.UseSqlite(new SqliteConnectionStringBuilder { DataSource = ":memory:" }.ToString()));
        services.AddScoped<IIssuePollQueries>(sp =>
            new IssuePollQueries(sp.GetRequiredService<DbContext>(), new NullGlobalSettingsQueries()));

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert
        using IServiceScope scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMergeQueueQueries>()
            .ShouldBeOfType<MergeQueueQueries>();
    }

    [Fact]
    public void AddMonitoringModule_RegistersMonitoringServiceAsHostedService()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddLogging();

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert — MonitoringService is registered as a hosted service
        IEnumerable<IHostedService> hostedServices = provider.GetServices<IHostedService>();
        hostedServices.ShouldContain(s => s is MonitoringService);
    }

    [Fact]
    public void AddMonitoringModule_RegistersMissedWebhookChangeRetentionServiceAsHostedService()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddLogging();

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert
        IEnumerable<IHostedService> hostedServices = provider.GetServices<IHostedService>();
        hostedServices.ShouldContain(s => s is MissedWebhookChangeRetentionService);
    }

    [Fact]
    public void AddMonitoringModule_RegistersIWebhookMetricsQueries()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddDbContext<DbContext, FoundryDbContext>(opts =>
            opts.UseSqlite(new SqliteConnectionStringBuilder { DataSource = ":memory:" }.ToString()));

        // Act
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Assert
        using IServiceScope scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IWebhookMetricsQueries>().ShouldBeOfType<WebhookMetricsQueries>();
    }

    [Fact]
    public void MapMonitoringEndpoints_ReturnsBuilder()
    {
        // Arrange
        Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app =
            new FakeEndpointRouteBuilder();

        // Act
        Microsoft.AspNetCore.Routing.IEndpointRouteBuilder result = app.MapMonitoringEndpoints();

        // Assert
        result.ShouldBeSameAs(app);
    }

    [Fact]
    public void AddMonitoringModule_GitHubHttpClient_HasMaxResponseContentBufferSize()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Act
        HttpClient client = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(typeof(GitHubHttpClient).Name);

        // Assert
        client.MaxResponseContentBufferSize.ShouldBe(MonitoringModule.MaxResponseContentBufferSize);
    }

    [Fact]
    public void AddMonitoringModule_GitLabHttpClient_HasMaxResponseContentBufferSize()
    {
        // Arrange
        ServiceCollection services = new();
        services.AddHttpClient();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddMonitoringModule();
        ServiceProvider provider = services.BuildServiceProvider();

        // Act
        HttpClient client = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(typeof(GitLabHttpClient).Name);

        // Assert
        client.MaxResponseContentBufferSize.ShouldBe(MonitoringModule.MaxResponseContentBufferSize);
    }

    private sealed class FakeEndpointRouteBuilder : Microsoft.AspNetCore.Routing.IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider =>
            new ServiceCollection().BuildServiceProvider();

        public ICollection<Microsoft.AspNetCore.Routing.EndpointDataSource> DataSources { get; } = [];

        public Microsoft.AspNetCore.Builder.IApplicationBuilder CreateApplicationBuilder() =>
            new Microsoft.AspNetCore.Builder.ApplicationBuilder(ServiceProvider);
    }
}
