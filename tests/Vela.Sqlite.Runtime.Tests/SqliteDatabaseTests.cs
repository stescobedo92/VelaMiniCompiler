using Vela.Sqlite;
using Vela.Runtime;
using Xunit;

namespace Vela.Sqlite.Runtime.Tests;

public sealed class SqliteDatabaseTests
{
    [Theory]
    [InlineData("SELECT 1 AS other")]
    [InlineData("SELECT NULL AS id")]
    [InlineData("SELECT 2147483648 AS id")]
    [InlineData("SELECT 1.5 AS id")]
    [InlineData("SELECT 1 AS id UNION ALL SELECT 2")]
    [InlineData("SELECT 1 AS id, 2 AS extra")]
    public void TypedReadRejectsInvalidShapeRangeAndCardinality(string sql)
    {
        using var database = VelaSqlite.Open(":memory:");
        Assert.Throws<VelaIoException>(() => database.ReadRows(sql, [], reader =>
            VelaRow.One(reader, ["id"], row => row.Read<int>(0), static _ => true)));
        Assert.Equal("[{\"ready\":1}]", database.Query("SELECT 1 AS ready"));
    }

    [Fact]
    public async Task ConcurrentStartupAndFailedBatchLeaveAConsistentJournal()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var connection = $"Data Source={Path.Combine(directory.FullName, "startup.db")};Pooling=False";
            File.WriteAllText(Path.Combine(directory.FullName, "001.sql"), "CREATE TABLE entries(id INTEGER);");
            var step = Path.Combine(directory.FullName, "002.sql");
            File.WriteAllText(step, "INSERT INTO nonexistent VALUES (1);");
            using var database = VelaSqlite.Open(connection);
            Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => database.Migrate(directory.FullName));
            Assert.Equal("[]", database.Query("SELECT name FROM sqlite_master WHERE name = 'entries'"));
            File.WriteAllText(step, "INSERT INTO entries VALUES (1);");
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                using var session = VelaSqlite.Open(connection);
                session.Migrate(directory.FullName);
            })));
            Assert.Equal("[{\"id\":1}]", database.Query("SELECT id FROM entries"));
            Assert.Equal("[{\"n\":2}]", database.Query("SELECT count(*) AS n FROM _vela_migrations"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void FailedInverseLeavesBothDataAndHistoryIntact()
    {
        using var database = VelaSqlite.Open(":memory:");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var down = Path.Combine(directory.FullName, "001.down.sql");
            File.WriteAllText(Path.Combine(directory.FullName, "001.sql"), "CREATE TABLE entries(id INTEGER);");
            File.WriteAllText(down, "DROP TABLE entries; DROP TABLE missing_table;");
            database.Migrate(directory.FullName);
            database.Execute("INSERT INTO entries VALUES (42)");
            Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => database.Revert(directory.FullName));
            Assert.Equal("[{\"id\":42}]", database.Query("SELECT id FROM entries"));
            File.WriteAllText(down, "DROP TABLE entries;");
            Assert.True(database.Revert(directory.FullName));
            Assert.False(database.Revert(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosedDatabase_RejectsOperationsWithVelaError(bool dispose)
    {
        using var database = VelaSqlite.Open(":memory:");
        if (dispose)
        {
            database.Dispose();
        }
        else
        {
            VelaSqlite.Close(database);
        }

        Assert.Throws<VelaIoException>(() => VelaSqlite.Query(database, "SELECT 1;"));
        Assert.Throws<VelaIoException>(() => VelaSqlite.Execute(database, "SELECT 1;"));
        Assert.Throws<VelaIoException>(() => VelaSqlite.ExecuteParams(database, "SELECT $1;", ["1"]));
        Assert.Throws<VelaIoException>(() => VelaSqlite.QueryParams(database, "SELECT $1;", ["1"]));
        Assert.Throws<VelaIoException>(() => VelaSqlite.Migrate(database, Path.GetTempPath()));
        VelaSqlite.Close(database);
        database.Dispose();
    }

    [Fact]
    public void OpenExecuteQueryMigrate_Roundtrip()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"vela-sqlite-{Guid.NewGuid():N}.db");
        try
        {
            using (var database = VelaSqlite.Open(databasePath))
            {
                Assert.Equal(0, VelaSqlite.Execute(database, "CREATE TABLE message(id INTEGER PRIMARY KEY, text TEXT NOT NULL);"));
                Assert.Equal(1, VelaSqlite.Execute(database, "INSERT INTO message(text) VALUES ('hello');"));
                Assert.Equal(1, VelaSqlite.Execute(database, "INSERT INTO message(text) VALUES ('world');"));

                var rows = VelaSqlite.Query(database, "SELECT id, text FROM message ORDER BY id;");
                Assert.Contains("\"id\":1", rows, StringComparison.Ordinal);
                Assert.Contains("\"text\":\"hello\"", rows, StringComparison.Ordinal);
                Assert.Contains("\"text\":\"world\"", rows, StringComparison.Ordinal);

                var migrationsDirectory = Path.Combine(Path.GetTempPath(), $"vela-migrations-{Guid.NewGuid():N}");
                Directory.CreateDirectory(migrationsDirectory);
                File.WriteAllText(Path.Combine(migrationsDirectory, "002_add.sql"), "ALTER TABLE message ADD COLUMN tag TEXT;");
                File.WriteAllText(Path.Combine(migrationsDirectory, "001_init.sql"), "CREATE TABLE IF NOT EXISTS audit(id INTEGER PRIMARY KEY, note TEXT);");

                VelaSqlite.Migrate(database, migrationsDirectory);
                VelaSqlite.Migrate(database, migrationsDirectory);

                var auditRows = VelaSqlite.Query(database, "SELECT note FROM audit;");
                Assert.Equal("[]", auditRows);

                var migrationRows = VelaSqlite.Query(database, "SELECT name FROM _vela_migrations ORDER BY name;");
                Assert.Contains("\"name\":\"001_init.sql\"", migrationRows, StringComparison.Ordinal);
                Assert.Contains("\"name\":\"002_add.sql\"", migrationRows, StringComparison.Ordinal);
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        finally
        {
            if (File.Exists(databasePath))
            {
                File.Delete(databasePath);
            }
        }
    }

    [Fact]
    public void Params_AreBoundNotInterpolated()
    {
        using var database = VelaSqlite.Open(":memory:");
        VelaSqlite.Execute(database, "CREATE TABLE note(id INTEGER PRIMARY KEY, text TEXT NOT NULL);");

        // The classic injection payload must be stored as data, leaving the table intact.
        const string payload = "x'); DROP TABLE note;--";
        Assert.Equal(1, VelaSqlite.ExecuteParams(database, "INSERT INTO note(text) VALUES ($1);", [payload]));
        Assert.Equal(1, VelaSqlite.ExecuteParams(database, "INSERT INTO note(text) VALUES ($1);", ["second"]));

        var found = VelaSqlite.QueryParams(database, "SELECT text FROM note WHERE text = $1;", [payload]);
        Assert.Contains("DROP TABLE", found, StringComparison.Ordinal);
        var all = VelaSqlite.Query(database, "SELECT COUNT(*) AS n FROM note;");
        Assert.Contains("\"n\":2", all, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeSqlite_IsNotVulnerableToCve20256965()
    {
        using var database = VelaSqlite.Open(":memory:");
        var rows = VelaSqlite.Query(database, "SELECT sqlite_version() AS v;");
        var versionText = rows.Split('"')[3];
        Assert.True(
            Version.Parse(versionText) >= new Version(3, 50, 2),
            $"Bundled SQLite {versionText} predates the CVE-2025-6965 fix (3.50.2).");
    }

    [Fact]
    public void MigrationFiles_AreSortedByName()
    {
        var migrationsDirectory = Path.Combine(Path.GetTempPath(), $"vela-migration-order-{Guid.NewGuid():N}");
        Directory.CreateDirectory(migrationsDirectory);
        try
        {
            File.WriteAllText(Path.Combine(migrationsDirectory, "010_second.sql"), "-- second");
            File.WriteAllText(Path.Combine(migrationsDirectory, "002_first.sql"), "-- first");
            File.WriteAllText(Path.Combine(migrationsDirectory, "100_third.sql"), "-- third");

            using var database = VelaSqlite.Open(":memory:");
            VelaSqlite.Migrate(database, migrationsDirectory);

            var applied = VelaSqlite.Query(database, "SELECT name FROM _vela_migrations ORDER BY name;");
            Assert.Equal(
                "[{\"name\":\"002_first.sql\"},{\"name\":\"010_second.sql\"},{\"name\":\"100_third.sql\"}]",
                applied);
        }
        finally
        {
            Directory.Delete(migrationsDirectory, recursive: true);
        }
    }
}
