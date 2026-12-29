using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Credentials.Domain.Entities;
using Foundry.Modules.Credentials.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.IntegrationTests.Modules.Monitoring;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Startup;

/// <summary>
/// Restores a backup by the steps of README.md § Backup and restore and starts a host on the restored files.
/// </summary>
public sealed class BackupRestoreTests : IDisposable
{
    private const string Token = "ghp_restored_account_token";
    private const string ApiKey = "sk-ant-restored";

    private readonly DirectoryInfo _database = Directory.CreateTempSubdirectory("foundry-db-");
    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("foundry-keys-");
    private readonly DirectoryInfo _backups = Directory.CreateTempSubdirectory("foundry-backups-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _database.Delete(recursive: true);
        _keys.Delete(recursive: true);
        _backups.Delete(recursive: true);
    }

    [Fact]
    public async Task WhenABackupIsRestoredWithItsKeys_HostStartsWithoutMigratingAndReadsTheSecrets()
    {
        // Arrange
        (string backup, Guid credentialId, string webhookSecret) = await WriteBackupFromFirstHostAsync();
        List<string> backedUpMigrations = await ReadAppliedMigrationsAsync(Path.Combine(backup, "foundry.db"));

        // Act
        RestoreFiles(backup, copyKeys: true);
        await using FoundryWebAppFactory second = StartHost();
        using HttpClient client = second.CreateClient();

        // Assert
        using (IServiceScope scope = second.Services.CreateScope())
        {
            FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
            GitHubCredential credential = await dbContext.Set<GitHubCredential>().SingleAsync(Ct);
            MonitoredRepository repository = await dbContext.Set<MonitoredRepository>().SingleAsync(Ct);
            ClaudeAccount account = await dbContext.Set<ClaudeAccount>().SingleAsync(Ct);

            credential.Token.ShouldBe(new ProviderToken.Present(Token));
            repository.EnsureWebhookSecret().ShouldBe(webhookSecret);
            account.AuthMode.ShouldBe(new AuthMode.ApiKey(new ApiKeyCredential.Present(ApiKey)));
        }

        (await ReadAppliedMigrationsAsync(second.Connection)).ShouldBe(backedUpMigrations, ignoreOrder: true);
        Directory.GetDirectories(_backups.FullName).ShouldHaveSingleItem();

        HttpResponseMessage response = await client.GetAsync(new Uri($"/api/accounts/{credentialId}/repositories", UriKind.Relative), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        IReadOnlyList<RepositorySummary>? repositories = await response.Content.ReadFromJsonAsync<IReadOnlyList<RepositorySummary>>(Ct);
        repositories.ShouldNotBeNull().ShouldHaveSingleItem().Slug.ShouldBe("octocat/hello-world");
    }

    [Fact]
    public async Task WhenABackupIsRestoredWithoutItsKeys_TheAccountTokenIsUnreadable()
    {
        // Arrange
        (string backup, _, _) = await WriteBackupFromFirstHostAsync();

        // Act
        RestoreFiles(backup, copyKeys: false);
        await using FoundryWebAppFactory second = StartHost();
        using IServiceScope scope = second.Services.CreateScope();
        GitHubCredential credential = await scope.ServiceProvider.GetRequiredService<FoundryDbContext>()
            .Set<GitHubCredential>().SingleAsync(Ct);

        // Assert
        credential.Token.ShouldBeOfType<ProviderToken.Unreadable>();
    }

    private FoundryWebAppFactory StartHost() => FoundryWebAppFactory.WithFileDatabaseAndKeyRing(
        _database,
        _keys,
        new Dictionary<string, string> { ["Backup:Directory"] = _backups.FullName });

    private async Task<(string Backup, Guid CredentialId, string WebhookSecret)> WriteBackupFromFirstHostAsync()
    {
        FoundryWebAppFactory first = StartHost();
        await using (first)
        {
            Guid credentialId;
            string webhookSecret;
            using (IServiceScope scope = first.Services.CreateScope())
            {
                FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
                GitHubCredential credential = GitHubCredential.Create(
                    AccountName.Create("restored-account").ValueOrThrow(),
                    new IssuedToken(Token, new TokenExpiry.NotChecked()),
                    BaseUrl.Create("https://github.com").ValueOrThrow());
                MonitoredRepository repository = new MonitoredRepositoryBuilder().Build();
                webhookSecret = repository.EnsureWebhookSecret();
                ClaudeAccount account = new ClaudeAccountBuilder().WithApiKey(ApiKey).Build();
                dbContext.AddRange(credential, repository, account);
                await dbContext.SaveChangesAsync(Ct);
                credentialId = credential.Id.Value;
            }

            await AccountSeeder.SetOwnerNamespacesAsync(first, credentialId, "octocat");

            DatabaseBackupWriter writer = first.Services.GetRequiredService<DatabaseBackupWriter>();
            string backup = await writer.WriteAsync(Path.Combine(_database.FullName, "foundry.db"), BackupKind.Daily, Ct);
            return (backup, credentialId, webhookSecret);
        }
    }

    // README.md § Backup and restore, Restore steps 2-4. Step 1 (stop Foundry) is disposing the first host and
    // clearing the connection pools; step 5 (start Foundry) is StartHost.
    private void RestoreFiles(string backup, bool copyKeys)
    {
        SqliteConnection.ClearAllPools();

        foreach (string name in new[] { "foundry.db", "foundry.db-wal", "foundry.db-shm" })
        {
            File.Delete(Path.Combine(_database.FullName, name));
        }

        foreach (FileInfo key in _keys.GetFiles("*.xml"))
        {
            key.Delete();
        }

        File.Copy(Path.Combine(backup, "foundry.db"), Path.Combine(_database.FullName, "foundry.db"));

        if (copyKeys)
        {
            foreach (string key in Directory.GetFiles(Path.Combine(backup, "dp-keys"), "*.xml"))
            {
                File.Copy(key, Path.Combine(_keys.FullName, Path.GetFileName(key)));
            }
        }
    }

    private static async Task<List<string>> ReadAppliedMigrationsAsync(string databaseFile)
    {
        await using SqliteConnection connection = new($"Data Source={databaseFile};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Ct);
        return await ReadAppliedMigrationsAsync(connection);
    }

    private static async Task<List<string>> ReadAppliedMigrationsAsync(SqliteConnection connection)
    {
        await using SqliteCommand query = connection.CreateCommand();
        query.CommandText = "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\";";
        await using SqliteDataReader reader = await query.ExecuteReaderAsync(Ct);
        List<string> ids = [];
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }
}
