using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Foundry.Modules.Credentials;
using Foundry.Modules.Credentials.Contracts;
using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Improvement;
using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Issues;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Monitoring;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.PackageSourceProxy;
using Foundry.Modules.Monitoring.Features.Webhooks.Ingress;
using Foundry.Modules.Monitoring.Features.Webhooks.StatusBroadcast;
using Foundry.Modules.Settings;
using Foundry.Modules.Workers;
using Foundry.Modules.Workers.Contracts;
using Foundry.ServiceDefaults;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Shared.Infrastructure.DataProtection;
using Foundry.Shared.Infrastructure.Http.Ingress;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.WebApi;
using Foundry.WebApi.Access;
using Foundry.WebApi.DeadLetters;
using Foundry.WebApi.Hubs;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

const string AngularDevServerPolicy = "AngularDevServer";
const string DataProtectionApplicationName = "Foundry";
const string LegacyDataProtectionApplicationNameKey = "DataProtection:LegacyApplicationName";
const string DocGenerationEntryAssemblyName = "GetDocument.Insider";

// GetDocument.Insider is the build-time OpenAPI doc generation tool entry point.
// When running under it, skip startup logic that requires a live database or filesystem:
// DataProtection key persistence, reading or creating the access key file, the OutboxRelayService background job,
// and startup migrations.
bool isDocGeneration = Assembly.GetEntryAssembly()?.GetName().Name == DocGenerationEntryAssemblyName;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
IngressKestrelBinding.AddIngressEndpoints(
    builder,
    new IngressPortSetting(WebhookIngressOptions.PortKey, WebhookIngressOptions.DefaultPort),
    new IngressPortSetting(PackageSourceProxyOptions.ProxyPortKey, PackageSourceProxyOptions.DefaultProxyPort));
builder.Services.ConfigureHttpJsonOptions(options =>
{
    // Registered once for every HTTP response, so no contracts enum reaches the dashboard as a number for want of a
    // per-enum attribute. The outbox, EF and worker-settings serializers keep their own options.
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.Converters.Add(new WorkerRunIdJsonConverter());
});

if (!isDocGeneration)
{
    builder.Services.AddDataProtection()
        .SetApplicationName(DataProtectionApplicationName)
        .PersistKeysToFileSystem(new DirectoryInfo("data/dp-keys"));
}

builder.Services.AddScoped<IntegrationEventCollector>();
builder.Services.AddScoped<OutboxSaveChangesInterceptor>();
string foundryConnectionString = builder.Configuration.GetConnectionString("foundry") ?? "Data Source=data/foundry.db";
builder.Services.AddDbContext<FoundryDbContext>((sp, options) =>
{
    options.UseSqlite(foundryConnectionString);
    options.AddInterceptors(
        sp.GetRequiredService<OutboxSaveChangesInterceptor>(),
        sp.GetRequiredService<WebhookStatusBroadcastInterceptor>());
});
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());
builder.Services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
builder.Services.AddScoped<IIntegrationEventDispatcher, OutboxIntegrationEventDispatcher>();
builder.Services.AddScoped<IIntegrationEventProcessor, IntegrationEventProcessor>();
// Outbox relay tuning is fixed code constants (ADR 0080), not operator-configurable:
// registered as a bare singleton so no IOptions<OutboxOptions> / appsettings binding exists.
builder.Services.AddSingleton(new OutboxOptions());
builder.Services.AddScoped<IOutboxDeadLetterQueries, OutboxDeadLetterQueries>();
builder.Services.AddScoped<IOutboxDeadLetterCommands, OutboxDeadLetterCommands>();
// Outside the !isDocGeneration block: Minimal APIs read an unregistered interface parameter as the request body.
builder.Services.AddSingleton<DatabaseBackupStatus>();
builder.Services.AddSingleton<IDatabaseBackupStatus>(sp => sp.GetRequiredService<DatabaseBackupStatus>());

if (!isDocGeneration)
{
    builder.Services.AddHostedService<OutboxRelayService>();

    // Read from the host's configuration when first resolved, which startup does before migrating, so a test host's
    // settings apply and an invalid value still stops startup.
    builder.Services.AddSingleton(sp => BackupOptions.FromConfiguration(sp.GetRequiredService<IConfiguration>()));
    builder.Services.TryAddSingleton(TimeProvider.System);
    builder.Services.AddSingleton(sp => new DatabaseBackupWriter(
        sp.GetRequiredService<BackupOptions>(),
        sp.GetRequiredService<IOptions<KeyManagementOptions>>(),
        sp.GetRequiredService<TimeProvider>(),
        DatabaseBackupWriter.ReadAvailableFreeSpace,
        sp.GetRequiredService<ILogger<DatabaseBackupWriter>>()));
    builder.Services.AddSingleton(VolumeResolver.System);
    builder.Services.AddHostedService<DailyDatabaseBackupService>();
}

// Settings first: hosted lifecycle services start in registration order, and the startup image rebuild
// (Workers) needs the GlobalSettings row SettingsSeeder creates on a fresh database.
builder.Services.AddSettingsModule();
builder.Services.AddCredentialsModule();
builder.Services.AddIssuesModule();
builder.Services.AddMonitoringModule();
builder.Services.AddWorkersModule();
builder.Services.AddImprovementModule();
builder.Services.AddOpenApi(options =>
{
    // Qualifies nested schema types by their outermost declaring type (e.g. "OuterSimpleName").
    // Collision-free as long as no two distinct nested endpoint DTO types share the same
    // outermost.Name + simpleName combination. A future collision would surface immediately
    // in the regenerated v1.json diff caught by CI.
    options.CreateSchemaReferenceId = (JsonTypeInfo jsonTypeInfo) =>
    {
        // WorkerRunIdJsonConverter flattens WorkerRunId to a bare UUID string on the wire.
        // Returning null here forces the schema to be inlined at each use site
        // as { type: "string", format: "uuid" } via the schema transformer below,
        // so the generated schema.ts keeps workerRunId: string (matching the wire shape).
        if (jsonTypeInfo.Type == typeof(WorkerRunId))
        {
            return null;
        }

        string? defaultId = OpenApiOptions.CreateDefaultSchemaReferenceId(jsonTypeInfo);
        if (defaultId is null)
        {
            return null;
        }

        Type outermost = jsonTypeInfo.Type;
        while (outermost.DeclaringType is Type declaring)
        {
            outermost = declaring;
        }

        return ReferenceEquals(outermost, jsonTypeInfo.Type)
            ? defaultId
            : outermost.Name + defaultId;
    };

    // WorkerRunIdJsonConverter flattens WorkerRunId to a bare UUID string on the wire.
    // This transformer ensures the inlined schema appears as { type: "string", format: "uuid" }
    // at every workerRunId field, preserving the wire shape visible to the Angular client.
    options.AddSchemaTransformer((OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken ct) =>
    {
        if (context.JsonTypeInfo.Type == typeof(WorkerRunId))
        {
            schema.Type = JsonSchemaType.String;
            schema.Format = "uuid";
            schema.Properties?.Clear();
        }

        // IssueSummary.State and IssueDetail.State stay strings because the registry owns the names; listing them
        // here lets the dashboard derive its state type from the generated schema.
        if (context.JsonPropertyInfo is { Name: "state", DeclaringType: Type declaringType }
            && (declaringType == typeof(IssueSummary) || declaringType == typeof(IssueDetail)))
        {
            schema.Enum = IssueStateRegistry.All.Select(name => (System.Text.Json.Nodes.JsonNode)name).ToList();
        }

        // A nullable enum property is written as oneOf [null, $ref] to the enum's shared schema, so a null in that
        // shared enum list would make every non-nullable use of the enum nullable as well.
        Type enumType = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
        if (enumType.IsEnum && schema.Enum is { } values)
        {
            for (int i = values.Count - 1; i >= 0; i--)
            {
                if (values[i] is null || values[i]!.GetValueKind() == System.Text.Json.JsonValueKind.Null)
                {
                    values.RemoveAt(i);
                }
            }
        }

        return Task.CompletedTask;
    });
});

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ConcurrencyConflictExceptionHandler>();

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
        options.PayloadSerializerOptions.Converters.Add(new WorkerRunIdJsonConverter()));
builder.Services.AddScoped<IIssueBroadcaster, SignalRIssueBroadcaster>();
builder.Services.AddScoped<ISuggestionBroadcaster, SignalRSuggestionBroadcaster>();
builder.Services.AddScoped<IAuditBroadcaster, SignalRAuditBroadcaster>();
builder.Services.AddSingleton<ISystemNotificationBroadcaster, SignalRSystemNotificationBroadcaster>();
builder.Services.AddSingleton<IRepositoryWebhookBroadcaster, SignalRRepositoryWebhookBroadcaster>();
builder.Services.AddSingleton<IRepositoryEligibilityBroadcaster, SignalRRepositoryEligibilityBroadcaster>();
builder.Services.AddSingleton<ILoginSessionBroadcaster, SignalRLoginSessionBroadcaster>();
builder.Services.AddScoped<IWorkerActivityBroadcaster, SignalRWorkerActivityBroadcaster>();
builder.Services.AddSingleton<IAgentActivityBroadcaster, SignalRAgentActivityBroadcaster>();
// Overrides the Credentials module's TryAddSingleton no-op with the real SignalR implementation.
// Must be registered AFTER AddCredentialsModule — the last AddSingleton wins for GetRequiredService.
builder.Services.AddSingleton<IUsageSnapshotBroadcaster, SignalRUsageSnapshotBroadcaster>();

builder.Services.AddOperatorSession();
builder.Services.AddDashboardOrigins();
builder.Services.AddCors();
builder.Services.AddOptions<CorsOptions>().Configure<DashboardOrigins>((options, dashboardOrigins) =>
    options.AddPolicy(AngularDevServerPolicy, policy =>
    {
        policy
            .WithOrigins([.. dashboardOrigins.Origins])
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    }));

WebApplication app = builder.Build();

GlobalExceptionLogging.Install(app.Services.GetRequiredService<ILoggerFactory>());

// Ingress port guard (ADR 0085): first in the pipeline so each ingress port (the public webhook port) exposes
// nothing but its own path prefix, and no other port serves that prefix.
app.UseIngressPortGuard();
app.UseDashboardAccessGuard();
app.UseExceptionHandler();

if (!isDocGeneration)
{
    app.Services.GetRequiredService<AccessKey>();
    app.Services.GetRequiredService<HandlerDedupIdentityRegistry>().Validate();
    app.Services.GetRequiredService<BackupOptions>();

    SqliteDataDirectory.EnsureExists(foundryConnectionString);

    await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
    FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
    await MigrationHistoryGuard.EnsureNoUnknownMigrationsAsync(dbContext.Database, app.Lifetime.ApplicationStopping);
    await PreMigrationBackup.RunAsync(
        dbContext.Database,
        app.Services.GetRequiredService<BackupOptions>(),
        app.Services.GetRequiredService<DatabaseBackupWriter>(),
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PreMigrationBackup)),
        app.Lifetime.ApplicationStopping);
    await dbContext.Database.MigrateAsync(app.Lifetime.ApplicationStopping);
    await scope.ServiceProvider.ReEncryptLegacyCiphertextAsync(
        dbContext,
        app.Configuration[LegacyDataProtectionApplicationNameKey],
        app.Lifetime.ApplicationStopping);
}

if (app.Environment.IsDevelopment())
{
    app.UseCors(AngularDevServerPolicy);
    app.MapOpenApi();
}

// Ingress ports are plain HTTP (the webhook port sits behind the operator's tunnel or reverse proxy, and workers reach the
// package source proxy over the Docker host gateway); never redirect them.
app.UseWhen(context => !IngressPortGuard.IsIngressPortRequest(context), branch => branch.UseHttpsRedirection());
app.UseAuthentication();
app.UseAuthorization();
app.UseStatusCodePages();

app.MapDefaultEndpoints();
app.MapOperatorSessionEndpoints();
app.MapDeadLetterEndpoints();
app.MapCredentialsEndpoints();
app.MapIssuesEndpoints();
app.MapMonitoringEndpoints();
app.MapWorkersEndpoints();
app.MapImprovementEndpoints();
app.MapSettingsEndpoints(settingsGroup => settingsGroup.MapDispatchPauseEndpoints());
app.MapHub<IssueHub>("/hubs/issues");
app.MapHub<SystemNotificationHub>("/hubs/system");
app.MapHub<WorkerHub>("/hubs/workers");
app.MapHub<SuggestionHub>("/hubs/suggestions");

await app.RunAsync();
