using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Foundry.Shared.Infrastructure.Outbox;
using Foundry.WebApi.Access;
using Foundry.WebApi.Persistence;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace Foundry.IntegrationTests;

/// <summary>
/// Test host for the Foundry web API on an in-memory database and without hosted services.
/// </summary>
/// <remarks>
/// A test class may share one host through <c>IClassFixture&lt;FoundryWebAppFactory&gt;</c> only when no
/// test in it writes to the database, changes a singleton service or replaces a service of the host, so
/// that each test's result is the same whichever test of the class runs first. A class that seeds data,
/// or that uses <c>WithOverrides</c> or another mode, constructs and disposes its own factory.
/// </remarks>
public sealed class FoundryWebAppFactory : WebApplicationFactory<Program>, IAsyncDisposable
{
    // Matches the server-side JSON options registered in Program.cs (camelCase property names,
    // string enum serialization). Tests that deserialize response bodies with enum properties must
    // pass these options to ReadFromJsonAsync so string enum tokens round-trip correctly.
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private const string LegacyApplicationNameSetting = "DataProtection:LegacyApplicationName";
    private const string InMemoryDataSource = ":memory:";

    private readonly SqliteConnection _connection;
    private readonly Action<IServiceCollection>? _serviceOverrides;

    // Set by the modes that run on a database file: the composed host and the file-database host.
    private readonly FileInfo? _databaseFile;
    private readonly bool _keepsHostedServices;

    // Created per composed host, so its daily backup is not written beside the temp database.
    private DirectoryInfo? _backupDirectory;

    // Set only by the file-database mode, which owns the directory its database file lives in.
    private DirectoryInfo? _databaseDirectory;
    private IReadOnlyDictionary<string, string>? _settings;

    // Per factory, so no host writes data/access-key into the repository; a test that restarts a host passes its own.
    private DirectoryInfo _accessKeyDirectory = Directory.CreateTempSubdirectory("foundry-access-key-");
    private bool _ownsAccessKeyDirectory = true;

    private DirectoryInfo? _persistentKeysDirectory;
    private string? _legacyApplicationName;

    public FoundryWebAppFactory()
        : this(OpenMigratedDatabase(InMemoryDataSource), serviceOverrides: null, databaseFile: null)
    {
    }

    private FoundryWebAppFactory(
        SqliteConnection connection,
        Action<IServiceCollection>? serviceOverrides,
        FileInfo? databaseFile,
        bool keepsHostedServices = false)
    {
        _connection = connection;
        _serviceOverrides = serviceOverrides;
        _databaseFile = databaseFile;
        _keepsHostedServices = keepsHostedServices;

        // The test server takes the request scheme from this address, so requests arrive as HTTPS and
        // UseHttpsRedirection passes them on without looking up an HTTPS port.
        ClientOptions.BaseAddress = new Uri("https://localhost");
    }

    public SqliteConnection Connection => _connection;

    /// <summary>The file the host reads its Access Key from.</summary>
    public FileInfo AccessKeyFile => new(Path.Combine(_accessKeyDirectory.FullName, "access-key"));

    private bool KeepsHostedServices => _keepsHostedServices;

    /// <summary>The backup directory the composed host writes its daily backup to.</summary>
    public DirectoryInfo? BackupDirectory => _backupDirectory;

    /// <summary>
    /// A client without an Operator Session, for requests that must succeed or fail as a caller who never signed in.
    /// <see cref="CreateClient()"/> signs its clients in.
    /// </summary>
    public HttpClient CreateAnonymousClient()
    {
#pragma warning disable CA2000 // The client disposes the handler with itself.
        CookieContainerHandler cookies = new() { InnerHandler = Server.CreateHandler() };
#pragma warning restore CA2000
        return new HttpClient(cookies) { BaseAddress = ClientOptions.BaseAddress };
    }

    /// <summary>
    /// A client signed in with the host's Access Key, so a test reaches the API as the operator does. Its cookie
    /// container keeps the session for later requests; <see cref="CreateAnonymousClient"/> opts out.
    /// </summary>
    public new HttpClient CreateClient() => CreateClient(ClientOptions);

    /// <inheritdoc cref="CreateClient()"/>
    public new HttpClient CreateClient(WebApplicationFactoryClientOptions options)
    {
        HttpClient client = base.CreateClient(options);

        // Callers create clients in constructors, so sign-in cannot be awaited. TestServer handles the request on the
        // thread pool, so blocking here cannot deadlock on the caller's synchronization context.
        SignInAsync(client).GetAwaiter().GetResult();

        return client;
    }

    private async Task SignInAsync(HttpClient client)
    {
        string accessKey = (await File.ReadAllTextAsync(AccessKeyFile.FullName)).Trim();
        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/api/session", UriKind.Relative), new { accessKey });
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"The test client could not sign in: POST /api/session answered {(int)response.StatusCode}.");
        }
    }

    /// <summary>
    /// A host whose Data Protection key ring, and Access Key when <paramref name="accessKeyDirectory"/> is given, live in
    /// directories the test owns, so a second host started on the same directories sees the same keys.
    /// </summary>
    public static FoundryWebAppFactory WithPersistentDataProtection(
        DirectoryInfo keysDirectory,
        string? legacyApplicationName = null,
        DirectoryInfo? accessKeyDirectory = null)
    {
        FoundryWebAppFactory factory = new()
        {
            _persistentKeysDirectory = keysDirectory,
            _legacyApplicationName = legacyApplicationName,
        };

        if (accessKeyDirectory is not null)
        {
            factory._accessKeyDirectory.Delete(recursive: true);
            factory._accessKeyDirectory = accessKeyDirectory;
            factory._ownsAccessKeyDirectory = false;
        }

        return factory;
    }

    public static FoundryWebAppFactory WithOverrides(Action<IServiceCollection> serviceOverrides) =>
        new(OpenMigratedDatabase(InMemoryDataSource), serviceOverrides, databaseFile: null);

    /// <summary>
    /// A host whose database starts empty, so its startup in <c>Program.cs</c> applies every migration.
    /// Every other host starts from a copy of <see cref="MigratedDatabaseTemplate"/>.
    /// </summary>
    public static FoundryWebAppFactory WithEmptyDatabase() =>
        new(OpenDatabase(InMemoryDataSource), serviceOverrides: null, databaseFile: null);

    /// <summary>
    /// The composed host: every hosted service runs at its production cadence against a fresh database
    /// file, and <paramref name="boundaryFakes"/> replaces only the external boundaries.
    /// </summary>
    public static FoundryWebAppFactory WithHostedServices(Action<IServiceCollection> boundaryFakes)
    {
        // Concurrent hosted services cannot share one SqliteConnection, so this mode runs on a database
        // file that every DbContext opens its own connection to, as production does.
        FileInfo databaseFile = new(Path.Combine(Path.GetTempPath(), $"foundry-smoke-{Guid.NewGuid():N}.db"));
        SqliteConnection connection = OpenMigratedDatabase(databaseFile.FullName);

        // In the default rollback journal a reader's shared lock makes a concurrent UPDATE ... RETURNING fail with
        // "database is locked" when it commits, and Microsoft.Data.Sqlite does not retry that commit. With every hosted
        // service polling, any read can race a write, so the test failed by chance. WAL lets readers and the one writer
        // run concurrently; the mode is stored in the file, so every connection the host opens uses it. It is set after
        // the template copy, which overwrites the file's header and with it the journal mode.
        using (SqliteCommand journalMode = connection.CreateCommand())
        {
            journalMode.CommandText = "PRAGMA journal_mode=WAL;";
            journalMode.ExecuteNonQuery();
        }

        return new FoundryWebAppFactory(connection, boundaryFakes, databaseFile, keepsHostedServices: true)
        {
            _backupDirectory = Directory.CreateTempSubdirectory("foundry-backups-"),
        };
    }

    /// <summary>
    /// A host without hosted services whose database is an empty file, named <c>foundry.db</c> in a temp directory the
    /// factory owns, so a test can migrate it partly before the host boots and inspect backups written beside it.
    /// </summary>
    public static FoundryWebAppFactory WithEmptyFileDatabase(
        IReadOnlyDictionary<string, string>? settings = null,
        Action<IServiceCollection>? serviceOverrides = null)
    {
        DirectoryInfo databaseDirectory = Directory.CreateTempSubdirectory("foundry-db-");
        FileInfo databaseFile = new(Path.Combine(databaseDirectory.FullName, "foundry.db"));
        return new FoundryWebAppFactory(OpenDatabase(databaseFile.FullName), serviceOverrides, databaseFile)
        {
            _databaseDirectory = databaseDirectory,
            _settings = settings,
        };
    }

    /// <summary>
    /// A host without hosted services on <c>foundry.db</c> in <paramref name="databaseDirectory"/>, with its Data Protection
    /// key ring in <paramref name="keysDirectory"/>. The test owns both directories, so a second host can start on the files
    /// a restore left there; the factory deletes neither.
    /// </summary>
    public static FoundryWebAppFactory WithFileDatabaseAndKeyRing(
        DirectoryInfo databaseDirectory,
        DirectoryInfo keysDirectory,
        IReadOnlyDictionary<string, string>? settings = null)
    {
        FileInfo databaseFile = new(Path.Combine(databaseDirectory.FullName, "foundry.db"));
        return new FoundryWebAppFactory(OpenDatabase(databaseFile.FullName), serviceOverrides: null, databaseFile)
        {
            _persistentKeysDirectory = keysDirectory,
            _settings = settings,
        };
    }

    private static SqliteConnection OpenMigratedDatabase(string dataSource)
    {
        SqliteConnection connection = OpenDatabase(dataSource);
        MigratedDatabaseTemplate.CopyInto(connection);
        return connection;
    }

    private static SqliteConnection OpenDatabase(string dataSource)
    {
        SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = dataSource }.ToString());
        connection.Open();
        return connection;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<FoundryDbContext>>();
            services.AddDbContext<FoundryDbContext>((sp, options) =>
            {
                if (_databaseFile is not null)
                {
                    options.UseSqlite(_connection.ConnectionString);
                }
                else
                {
                    options.UseSqlite(_connection);
                }

                options.AddInterceptors(sp.GetRequiredService<OutboxSaveChangesInterceptor>());

                // Production only warns on First without OrderBy or a filter; failing here makes a query that does not
                // state which row it reads fail the test that reaches it instead of hiding in the log.
                options.ConfigureWarnings(warnings => warnings.Throw(CoreEventId.FirstWithoutOrderByAndFilterWarning));
            });

            if (!KeepsHostedServices)
            {
                services.RemoveAll<IHostedService>();

                // Re-register OutboxRelayService as a plain singleton so integration tests can resolve
                // it and call TickForTest to drive one relay pass deterministically, without starting
                // the background timer loop (R1 from the outbox design).
                services.AddSingleton<OutboxRelayService>();
            }

            // Ephemeral keys by default so tests do not depend on a persistent key store;
            // a persistent key ring lets a test seed ciphertext before the host boots.
            IDataProtectionBuilder dataProtection = services.AddDataProtection();
            if (_persistentKeysDirectory is null)
            {
                dataProtection.UseEphemeralDataProtectionProvider();
            }
            else
            {
                dataProtection.PersistKeysToFileSystem(_persistentKeysDirectory);
            }

            services.RemoveAll<AccessKeyStore>();
            services.AddSingleton(sp => new AccessKeyStore(AccessKeyFile, sp.GetRequiredService<ILogger<AccessKeyStore>>()));

            _serviceOverrides?.Invoke(services);
        });

        if (_legacyApplicationName is not null)
        {
            builder.UseSetting(LegacyApplicationNameSetting, _legacyApplicationName);
        }

        if (_backupDirectory is not null)
        {
            builder.UseSetting("Backup:Directory", _backupDirectory.FullName);
        }

        foreach ((string key, string value) in _settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }

        // Each host boot otherwise prints its Information startup lines to the console, burying test output in CI.
        // Only the console provider is raised: CapturedLogs keeps Information for smoke-test diagnostics.
        builder.ConfigureLogging(logging => logging.AddFilter<ConsoleLoggerProvider>(category: null, LogLevel.Warning));

        builder.UseEnvironment("Testing");
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (_databaseFile is null)
        {
            await _connection.DisposeAsync();
            await base.DisposeAsync();
        }
        else
        {
            // The host stops first so no hosted service still writes to the file when it is deleted.
            await base.DisposeAsync();
            await _connection.DisposeAsync();
            SqliteConnection.ClearAllPools();
            _databaseFile.Delete();
            _backupDirectory?.Delete(recursive: true);
            _databaseDirectory?.Delete(recursive: true);
        }

        if (_ownsAccessKeyDirectory)
        {
            _accessKeyDirectory.Delete(recursive: true);
        }
    }
}
