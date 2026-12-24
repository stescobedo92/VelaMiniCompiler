using Vela.Runtime;
using Vela.Sqlite;
using Xunit;

namespace Vela.Sqlite.Runtime.Tests;

public sealed class SqliteFailureTests
{
    private const string Here = "app.vela:4:9";

    [Fact]
    public void TheNameOfAFileCanHaveAnEqualsSign()
    {
        var folder = Directory.CreateTempSubdirectory("vela-sqlite-names-").FullName;
        try
        {
            var path = Path.Combine(folder, "a=1;Mode=Memory.db");
            VelaSqliteDatabase.Open(path, Here).Close();
            VelaSqliteDatabase.Open($"Data Source={Path.Combine(folder, "b.db")}", Here).Close();
            VelaSqliteDatabase.Open($" datasource = {Path.Combine(folder, "c.db")}; Pooling=False", Here).Close();

            Assert.Equal(["a=1;Mode=Memory.db", "b.db", "c.db"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("INSERT INTO parent VALUES (1, 1, 'b')", "unique", "1555")]
    [InlineData("INSERT INTO parent VALUES (2, 1, 'a')", "unique", "2067")]
    [InlineData("INSERT INTO parent VALUES (2, NULL, 'b')", "not_null", "1299")]
    [InlineData("INSERT INTO parent VALUES (2, -1, 'b')", "check", "275")]
    [InlineData("INSERT INTO typed VALUES ('text')", "check", "3091")]
    [InlineData("INSERT INTO child VALUES (9)", "foreign_key", "787")]
    [InlineData("INSRT INTO parent VALUES (2, 1, 'b')", "syntax", "1")]
    [InlineData("SELECT * FROM missing", "syntax", "1")]
    [InlineData("SELECT $1", "other", "")]
    public async Task EachOperationTellsWhatTheEngineRejected(string sql, string kind, string code)
    {
        using var database = Create();
        Action[] operations =
        [
            () => database.Execute(sql, Here),
            () => database.Query(sql, Here),
            () => database.ExecuteTyped(sql, [], Here),
            () => database.ReadRows(sql, [], static reader => reader.Read(), Here)
        ];
        foreach (var operation in operations)
        {
            Check(Assert.Throws<VelaDatabaseException>(operation));
        }

        Check(await Assert.ThrowsAsync<VelaDatabaseException>(() => database.ExecuteTypedAsync(sql, [], default, Here)));
        Check(await Assert.ThrowsAsync<VelaDatabaseException>(() => database.ReadRowsAsync(sql, [], static (reader, token) => reader.ReadAsync(token), default, Here)));

        void Check(VelaDatabaseException failure)
        {
            Assert.Equal((kind, code, Here), (failure.Kind, failure.Code, failure.SourceLocation));
            Assert.EndsWith($"({Here})", failure.Message, StringComparison.Ordinal);
            Assert.NotNull(failure.InnerException);
        }
    }

    [Fact]
    public void AFileThatIsNotADatabaseIsUnavailable()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "This file has only text, but it is long enough to be read as a database.");
            Assert.Equal(("unavailable", "14"), Read(Assert.Throws<VelaDatabaseException>(() => VelaSqlite.Open(Path.Combine(file, "a.db"), Here))));
            Assert.Equal(("unavailable", ""), Read(Assert.Throws<VelaDatabaseException>(() => VelaSqlite.Open("name=value", Here))));
            Assert.Equal(("unavailable", ""), Read(Assert.Throws<VelaDatabaseException>(() => VelaSqlite.Open(" ", Here))));
            using var database = VelaSqlite.Open(file, Here);
            Assert.Equal(("unavailable", "26"), Read(Assert.Throws<VelaDatabaseException>(() => database.Query("SELECT * FROM sqlite_master", Here))));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void AnotherWriterMakesTheDatabaseBusy()
    {
        var file = Path.GetTempFileName();
        try
        {
            using var first = VelaSqlite.Open(file);
            using var second = VelaSqlite.Open($"Data Source={file};Default Timeout=1");
            first.Execute("CREATE TABLE entry(id INTEGER)");
            first.Begin();
            first.Execute("INSERT INTO entry VALUES (1)");
            Assert.Equal(("busy", "5"), Read(Assert.Throws<VelaDatabaseException>(() => second.Execute("INSERT INTO entry VALUES (2)", Here))));
            first.Rollback();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ATransactionOutOfOrderIsADatabaseFailure()
    {
        using var database = Create();
        Assert.Throws<VelaDatabaseException>(() => database.Commit(Here));
        Assert.Throws<VelaDatabaseException>(() => database.Rollback(Here));
        database.Begin(Here);
        Assert.Equal(Here, Assert.Throws<VelaDatabaseException>(() => database.Begin(Here)).SourceLocation);
        Assert.Throws<VelaDatabaseException>(() => database.Migrate(".", Here));
        Assert.Throws<VelaDatabaseException>(() => database.Revert(".", Here));
    }

    [Fact]
    public void AMissingFolderOfMigrationsIsAFileFailure()
    {
        using var database = Create();
        Assert.Equal(Here, Assert.Throws<VelaIoException>(() => database.Migrate("missing-folder", Here)).SourceLocation);
    }

    [Fact]
    public async Task CheckedOperationsKeepTheirLocation()
    {
        using var database = Create();
        VelaTable[] tables = [new("parent", [new("other", "INTEGER")])];
        Assert.Equal(Here, Assert.Throws<VelaIoException>(() => database.ExecuteChecked("DELETE FROM parent", [], tables, Here)).SourceLocation);
        Assert.Equal(Here, Assert.Throws<VelaIoException>(() => database.ReadChecked("SELECT 1", [], tables, static reader => reader.Read(), Here)).SourceLocation);
        Assert.Equal(Here, (await Assert.ThrowsAsync<VelaIoException>(() => database.ExecuteCheckedAsync("DELETE FROM parent", [], tables, default, Here))).SourceLocation);
        Assert.Equal(Here, Assert.Throws<VelaIoException>(() => database.ReadRows("SELECT 1 AS a", [],
            static reader => VelaRow.One(reader, ["b"], static row => row.Read<int>(0), static _ => true), Here)).SourceLocation);
        database.Close();
        Assert.Equal(("unavailable", ""), Read(Assert.Throws<VelaDatabaseException>(() => database.Matches(tables[0], Here))));
        Assert.Equal(("unavailable", ""), Read(await Assert.ThrowsAsync<VelaDatabaseException>(() => database.ExecuteCheckedAsync("SELECT 1", [], tables, default, Here))));
    }

    [Fact]
    public async Task ACancelledOperationIsACancellation()
    {
        using var database = Create();
        var cancelled = new CancellationToken(canceled: true);
        Assert.Equal(Here, (await Assert.ThrowsAsync<VelaCancellationException>(() => database.ExecuteTypedAsync("SELECT 1", [], cancelled, Here))).SourceLocation);
        await Assert.ThrowsAsync<VelaCancellationException>(() => database.ReadRowsAsync("SELECT 1", [], static (reader, token) => reader.ReadAsync(token), cancelled, Here));
        await Assert.ThrowsAsync<VelaCancellationException>(() => database.ExecuteCheckedAsync("SELECT 1", [], [], cancelled, Here));
    }

    [Theory]
    [InlineData("", "a;b.db", true)]
    [InlineData("Data Source=", "a.db", true)]
    [InlineData("Pooling=True;Data Source=", "a.db", false)]
    public void AClosedDatabaseReleasesItsFileUnlessItAsksForAPool(string prefix, string name, bool isFree)
    {
        var folder = Directory.CreateTempSubdirectory();
        var file = Path.Combine(folder.FullName, name);
        using var database = VelaSqlite.Open(prefix + file);
        database.Execute("CREATE TABLE entry(id INTEGER)");
        database.Close();
        if (isFree || !OperatingSystem.IsWindows())
        {
            File.Delete(file);
        }
        else
        {
            Assert.Throws<IOException>(() => File.Delete(file));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }

        folder.Delete(recursive: true);
    }

    private static VelaSqliteDatabase Create()
    {
        var database = VelaSqlite.Open(":memory:");
        database.Execute("""
            PRAGMA foreign_keys = ON;
            CREATE TABLE parent(id INTEGER PRIMARY KEY, amount INTEGER NOT NULL CHECK(amount > 0), name TEXT UNIQUE);
            CREATE TABLE child(id INTEGER REFERENCES parent(id));
            CREATE TABLE typed(id INTEGER) STRICT;
            INSERT INTO parent VALUES (1, 1, 'a');
            """);
        return database;
    }

    private static (string Kind, string Code) Read(VelaDatabaseException failure) => (failure.Kind, failure.Code);
}
