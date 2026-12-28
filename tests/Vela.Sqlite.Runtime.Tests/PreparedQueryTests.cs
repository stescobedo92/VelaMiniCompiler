using Microsoft.Data.Sqlite;
using Vela.Runtime;
using Vela.Sqlite;
using Xunit;

namespace Vela.Sqlite.Runtime.Tests;

public sealed class PreparedQueryTests
{
    private const string Select = "SELECT $1 AS id";

    [Fact]
    public async Task ReusesOnlyIdleStatementsAndBindsAgainInsideAndOutsideTransactions()
    {
        using var db = VelaSqlite.Open(":memory:");
        var handle = db.ReadRows(Select, [1], static reader => ((SqliteDataReader)reader).Handle!);
        Assert.False(handle.IsClosed);
        db.Begin();
        var result = await db.ReadRowsAsync(Select, [2], async (reader, token) =>
        {
            Assert.Same(handle, ((SqliteDataReader)reader).Handle);
            Assert.Equal(3, db.ReadRows(Select, [3], inner =>
            {
                Assert.NotSame(handle, ((SqliteDataReader)inner).Handle);
                Assert.True(inner.Read());
                return inner.GetInt32(0);
            }));
            Assert.True(await reader.ReadAsync(token));
            return reader.GetInt32(0);
        }, default);
        Assert.Equal(2, result);
        db.Rollback();
        Assert.True(db.ReadRows(Select, [DBNull.Value], static reader => reader.Read() && reader.IsDBNull(0)));
        db.Begin();
        Assert.Same(handle, db.ReadRows(Select, [4], static reader => ((SqliteDataReader)reader).Handle));
        db.Commit();
        db.Close();
        Assert.True(handle.IsClosed);
        Assert.Throws<VelaDatabaseException>(() => db.Query(Select));
    }

    [Fact]
    public void MissingParametersAndFailedMappersCannotPoisonTheNextCall()
    {
        using var db = VelaSqlite.Open(":memory:");
        var first = db.ReadRows(Select, [55], static reader => ((SqliteDataReader)reader).Handle!);
        var error = Assert.Throws<VelaDatabaseException>(() => db.Query(Select, "data.vela:2:3"));
        Assert.Equal("data.vela:2:3", error.SourceLocation);
        Assert.True(first.IsClosed);
        var second = db.ReadRows(Select, [66], static reader => ((SqliteDataReader)reader).Handle!);
        Assert.Throws<VelaIoException>(() => db.ReadRows<int>(Select, [77], static _ => throw new VelaIoException("bad row")));
        Assert.True(second.IsClosed);
        Assert.Equal("""[{"id":"hello"}]""", db.QueryParams(Select, ["hello"]));
    }

    [Fact]
    public void OnlyShortSingleSelectsWithFixedSizeBindingsAreKeptAndTheCacheIsBounded()
    {
        using var db = VelaSqlite.Open(":memory:");
        var handles = Enumerable.Range(0, 64).Select(id =>
            db.ReadRows($"SELECT {id} AS n", [], static reader => ((SqliteDataReader)reader).Handle!)).ToArray();
        Assert.InRange(handles.Count(static handle => !handle.IsClosed), 1, 16);
        Assert.True(db.ReadRows(Select, ["sensitive"], static reader => ((SqliteDataReader)reader).Handle!).IsClosed);
        Assert.True(db.ReadRows("SELECT 1; SELECT 2", [], static reader => ((SqliteDataReader)reader).Handle!).IsClosed);
        db.Close();
        Assert.All(handles, static handle => Assert.True(handle.IsClosed));
    }

    [Fact]
    public void RowsRetainEscapingAndStorageTypesAfterSchemaAndDataChanges()
    {
        using var db = VelaSqlite.Open(":memory:");
        db.Execute("CREATE TABLE records(id INTEGER, note TEXT)");
        const string Query = "SELECT * FROM records";
        Assert.Equal("[]", db.Query(Query));
        db.ExecuteTyped("INSERT INTO records VALUES ($1,$2)", [long.MinValue, "é\n\\\"\t\r\u0001\u0080"]);
        db.Execute("ALTER TABLE records ADD COLUMN data BLOB");
        db.Execute("UPDATE records SET data = X'010203'");
        Assert.Equal("""[{"id":-9223372036854775808,"note":"é\n\\\"\t\r\u0001\u0080","data":"AQID"}]""", db.Query(Query));
        Assert.Equal("""[{"na\"me":1.25,"empty":null}]""", db.Query("SELECT 1.25 AS 'na\"me', NULL AS empty"));
    }
}
