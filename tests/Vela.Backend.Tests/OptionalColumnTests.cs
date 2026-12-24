using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Columns that can be null, which are optional fields of a record.</summary>
public sealed class OptionalColumnTests
{
    [Theory]
    [InlineData("sqlite", "SqliteDatabase")]
    [InlineData("duckdb", "DuckDatabase")]
    public async Task EveryTypeOfAColumnCanBeNull(string module, string type)
    {
        var (exitCode, output, error) = await RuntimeFailureTests.RunAsync($$"""
            include vela.core.{{module}} as db;
            include vela.core.bytes as bytes;
            include vela.core.date as date;
            include vela.core.time as time;
            include vela.core.uuid as uuid;
            @table("person")
            record Person { id: Int; @max_length(20) name: Text?; age: Int?; big: Long?; small: UInt?; rate: Double?; active: Bool?; born: Date?; seen: Instant?; code: Uuid?; photo: Bytes?; }
            record ById { id: Int; }
            record Email { id: Int; name: Text?; }
            record ByName { name: Text; }
            record Names { name: Text?; total: Long; }
            record Group { name: Text?; count: Long; }
            fn add(conn: {{type}}, person: Person) -> Int {
                return db.execute_checked(conn, "INSERT INTO person (id, name, age, big, small, rate, active, born, seen, code, photo) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)", person);
            }
            fn main() -> Void {
                let conn = db.open(":memory:");
                db.create_table<Person>(conn);
                print(db.matches_table<Person>(conn));
                let full = Person(1, some<Text>("Ana"), some<Int>(30), some<Long>(5000000000L), some<UInt>(4000000000U), some<Double>(1.5), some<Bool>(false), some<Date>(date.from_parts(1996, 2, 29)), some<Instant>(time.parse("2026-12-23T10:00:00.25Z").value), some<Uuid>(uuid.parse("0f8fad5b-d9cb-469f-a165-70867728950e").value), some<Bytes>(bytes.encode("abc")));
                let empty = Person(2, none<Text>(), none<Int>(), none<Long>(), none<UInt>(), none<Double>(), none<Bool>(), none<Date>(), none<Instant>(), none<Uuid>(), none<Bytes>());
                print(add(conn, full));
                print(add(conn, empty));
                let read = db.select_where<Person>(conn, "person", ById(1))[0];
                print($"{read.name.value} {read.age.value} {read.big.value} {read.small.value} {read.rate.value} {read.active.value} {date.to_text(read.born.value)} {read.seen == full.seen} {read.code == full.code} {bytes.hex(read.photo.value)}");
                let absent = db.query_one<Person>(conn, "SELECT * FROM person WHERE id = $1", ById(2)).value;
                print($"{absent.name.has_value} {absent.age.has_value} {absent.big.has_value} {absent.small.has_value} {absent.rate.has_value} {absent.active.has_value} {absent.born.has_value} {absent.seen.has_value} {absent.code.has_value} {absent.photo.has_value}");
                print(db.query_checked<Email>(conn, "SELECT id, name FROM person WHERE name IS NULL")[0].id);
                print(db.query_checked<Email>(conn, "SELECT id, name FROM person WHERE name IS NOT NULL AND name = $1", ByName("Ana"))[0].id);
                print(db.execute_checked(conn, "UPDATE person SET name = $1 WHERE id = $2", Change(none<Text>(), 1)));
                print(db.execute_checked(conn, "UPDATE person SET name = $1 WHERE id = $2", Rename("Eva", 2)));
                print(db.query_checked<Email>(conn, "SELECT id, name FROM person WHERE name IS NULL")[0].id);
                print(db.group_count<Group>(conn, "person.name", ById(2))[0].name.value);
                db.close(conn);
            }
            record Change { name: Text?; id: Int; }
            record Rename { name: Text; id: Int; }
            """);

        Assert.Equal(("", 0), (error, exitCode));
        Assert.Equal(
            ["True", "1", "1", "Ana 30 5000000000 4000000000 1.5 False 1996-02-29 True True 616263",
             "False False False False False False False False False False", "2", "1", "1", "1", "1", "Eva"],
            output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public async Task ATableWithAnotherIdeaOfNullIsAnotherTable()
    {
        var (exitCode, output, error) = await RuntimeFailureTests.RunAsync("""
            include vela.core.sqlite as db;
            @table("person")
            record Person { id: Int; name: Text?; }
            fn show(columns: Text) -> Void {
                let conn = db.open(":memory:");
                db.execute(conn, "CREATE TABLE person (" + columns + ")");
                print(db.matches_table<Person>(conn));
                db.close(conn);
            }
            fn main() -> Void {
                show("id INTEGER NOT NULL, name TEXT");
                show("id INTEGER PRIMARY KEY, name TEXT");
                show("id INTEGER NOT NULL, name TEXT NOT NULL");
                show("id INTEGER, name TEXT");
                show("id INTEGER NOT NULL, name TEXT AS ('a')");
            }
            """);

        Assert.Equal(("", 0), (error, exitCode));
        Assert.Equal(["True", "True", "False", "False", "False"], output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }

    [Theory]
    [InlineData("db.query_checked<Name>(conn, \"SELECT name FROM person\");", "Projection 'name' (Text?) does not match the result record.")]
    [InlineData("db.query_checked<Email>(conn, \"SELECT id, name FROM person WHERE id IS NULL\");", "The column 'id' is never null.")]
    [InlineData("db.query_checked<Email>(conn, \"SELECT id, name FROM person WHERE name = $1\", MaybeName(none<Text>()));", "Expected a positional parameter of type Text, got '$1'.")]
    [InlineData("db.execute_checked(conn, \"UPDATE person SET id = $1 WHERE name IS NULL\", MaybeId(none<Int>()));", "Expected a positional parameter of type Int, got '$1'.")]
    [InlineData("db.select_where<Email>(conn, \"person\", MaybeName(none<Text>()));", "The filter 'name' cannot be optional, because a comparison with null is never true.")]
    public void AWrongUseOfNullIsRefused(string statement, string message)
    {
        var compilation = VelaCompiler.Compile(new SourceText($$"""
            include vela.core.sqlite as db;
            @table("person")
            record Person { id: Int; name: Text?; }
            record Email { id: Int; name: Text?; }
            record Name { name: Text; }
            record MaybeName { name: Text?; }
            record MaybeId { id: Int?; }
            fn main() -> Void { let conn = db.open(":memory:"); {{statement}} }
            """, "program.vela"));

        Assert.Equal(message, Assert.Single(compilation.Diagnostics).Message);
    }

    [Fact]
    public async Task ALimitOfAnOptionalFieldCountsOnlyWhenThereIsAValue()
    {
        var (exitCode, output, error) = await RuntimeFailureTests.RunAsync("""
            include vela.core.json as json;
            include vela.core.sqlite as db;
            include vela.core.yaml as yaml;
            record Note { @max_length(3) text: Text?; @required other: Text?; }
            record Key { id: Int; }
            fn main() -> Void {
                print(json.read<Note>("{\"text\":\"abcd\"}"));
                print(json.read<Note>("{\"text\":\"abc\",\"other\":\" \"}"));
                print(json.read<Note>("{\"text\":null}"));
                print(yaml.deserialize<Note>("text: abcd\n").has_value);
                print(yaml.deserialize<Note>("text: abc\n").has_value);
                let conn = db.open(":memory:");
                print(db.query_one<Note>(conn, "SELECT 'abc' AS text, NULL AS other", Key(1)).has_value);
                try {
                    print(db.query_one<Note>(conn, "SELECT 'abcd' AS text, NULL AS other", Key(1)).has_value);
                }
                catch VelaRuntimeException problem {
                    print("too long");
                }
                db.close(conn);
            }
            """);

        Assert.Equal(("", 0), (error, exitCode));
        Assert.Equal(
            ["Err(text: it must have at most 3 characters)", "Err(other: it must not be empty)", "Ok(Note { text = None, other = None })", "False", "True", "True", "too long"],
            output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }
}
