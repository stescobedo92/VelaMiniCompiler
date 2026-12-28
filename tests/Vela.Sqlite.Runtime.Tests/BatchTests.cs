using Vela.Runtime;
using Xunit;

namespace Vela.Sqlite.Runtime.Tests;

public sealed class BatchTests
{
    [Fact]
    public void InvalidRowArityDiscardsPriorWritesAndKeepsTheConnectionUsable()
    {
        using var db = VelaSqlite.Open(":memory:");
        db.Execute("CREATE TABLE items (name TEXT)");
        const string Insert = "INSERT INTO items VALUES ($1)";
        var rows = new VelaVector<VelaVector<string>>([new(["one"]), new(["two", "extra"])]);
        Assert.Throws<VelaFormatException>(() => db.ExecuteBatch(Insert, rows));
        Assert.Equal("[]", db.Query("SELECT * FROM items"));
        db.Begin();
        db.ExecuteParams(Insert, ["original"]);
        Assert.Throws<VelaDatabaseException>(() => db.ExecuteBatch(Insert, rows));
        db.Commit();
        Assert.Equal("""[{"name":"original"}]""", db.Query("SELECT * FROM items"));
    }

    [Fact]
    public void BatchRollsBackOnConstraintFailureAndStreamStopsAtOneRow()
    {
        using var db = VelaSqlite.Open(":memory:");
        db.Execute("CREATE TABLE items (name TEXT UNIQUE)");
        var rows = new VelaVector<VelaVector<string>>([new(["one"]), new(["two"])]);
        const string Insert = "INSERT INTO items VALUES ($1)";
        Assert.Equal(2, db.ExecuteBatch(Insert, rows));
        rows[0][0] = "three";
        Assert.Throws<VelaDatabaseException>(() => db.ExecuteBatch(Insert, rows));
        var first = "";
        Assert.Equal(1, db.EachRow("SELECT * FROM items ORDER BY rowid", [], json =>
        {
            first = json;
            return false;
        }));
        Assert.Equal("""{"name":"one"}""", first);
        Assert.Equal("""[{"name":"one"},{"name":"two"}]""", db.Query("SELECT * FROM items ORDER BY rowid"));
    }
}
