# vela.core.sqlite

SQLite with typed rows, transactions and migrations.

```vela
include vela.core.sqlite as sqlite;

record Note {
    id: Int;
    body: Text;
}

record Key {
    id: Int;
}

fn main() -> Void {
    let db = sqlite.open(":memory:");
    defer sqlite.close(db);
    sqlite.execute(db, "CREATE TABLE note(id INTEGER, body TEXT)");
    sqlite.execute(db, "INSERT INTO note VALUES (1, 'Buy bread')");
    let note = sqlite.query_one<Note>(db, "SELECT id, body FROM note WHERE id = $1", Key(1));
    if note.has_value {
        print(note.value.body);
    }
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.14.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `sqlite.begin(SqliteDatabase) -> Void` |
| `sqlite.commit(SqliteDatabase) -> Void` |
| `sqlite.rollback(SqliteDatabase) -> Void` |
| `sqlite.revert(SqliteDatabase, Text) -> Bool` |
| `sqlite.open(Text) -> SqliteDatabase` |
| `sqlite.execute(SqliteDatabase, Text) -> Int` |
| `sqlite.execute_params(SqliteDatabase, Text, List<Text>) -> Int` |
| `sqlite.execute_batch(SqliteDatabase, Text, List<List<Text>>) -> Int` |
| `sqlite.each_row(SqliteDatabase, Text, List<Text>, fn(Text) -> Bool) -> Int` |
| `sqlite.query(SqliteDatabase, Text) -> Text` |
| `sqlite.query_params(SqliteDatabase, Text, List<Text>) -> Text` |
| `sqlite.migrate(SqliteDatabase, Text) -> Void` |
| `sqlite.close(SqliteDatabase) -> Void` |

The guide explains the arguments of these functions: `sqlite.query_one`, `sqlite.query_many`, `sqlite.select_where`, `sqlite.create_table`, `sqlite.matches_table`, `sqlite.select_range`, `sqlite.select_join`, `sqlite.group_count`, `sqlite.query_checked`, `sqlite.query_many_async`, `sqlite.query_checked_async`, `sqlite.execute_typed`, `sqlite.execute_checked`, `sqlite.execute_typed_async`, `sqlite.execute_checked_async`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/sql-engines.html#sqlite).
