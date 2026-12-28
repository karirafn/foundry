using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Persistence.DatabaseBackupWriterTests;

public sealed class VerifyAsync : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("foundry-verify-");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task WhenQuickCheckReportsAProblem_ItThrowsWithTheResult()
    {
        // Arrange
        string copy = Path.Combine(_root.FullName, "foundry.db");
        await using (SqliteConnection connection = new($"Data Source={copy};Pooling=False"))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            BackupScene.Execute(connection, "PRAGMA page_size=4096; CREATE TABLE items (id INTEGER PRIMARY KEY, value TEXT NOT NULL);");
            BackupScene.Execute(connection, "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 2000) INSERT INTO items (value) SELECT hex(randomblob(32)) FROM n;");
        }

        // An interior page of the table's b-tree overwritten with garbage, as a torn write would leave it.
        await using (FileStream file = new(copy, FileMode.Open, FileAccess.Write))
        {
            file.Seek(4096 * 3, SeekOrigin.Begin);
            await file.WriteAsync(Enumerable.Repeat((byte)0xFF, 4096).ToArray(), TestContext.Current.CancellationToken);
        }

        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => DatabaseBackupWriter.VerifyAsync(copy, TestContext.Current.CancellationToken));

        // Assert
        thrown.Message.ShouldStartWith("PRAGMA quick_check on the copy returned '");
    }
}
