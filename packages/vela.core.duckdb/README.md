# vela.core.duckdb

Analyze data with DuckDB, in memory or in a file.

```vela
include vela.core.duckdb as duckdb;

fn main() -> Void {
    let db = duckdb.open(":memory:");
    defer duckdb.close(db);
    duckdb.execute(db, "CREATE TABLE sale(amount INTEGER)");
    duckdb.execute(db, "INSERT INTO sale VALUES (3), (4)");
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `duckdb.open(Text) -> DuckDatabase` |
| `duckdb.close(DuckDatabase) -> Void` |
| `duckdb.execute(DuckDatabase, Text) -> Int` |
| `duckdb.migrate(DuckDatabase, Text) -> Void` |
| `duckdb.revert(DuckDatabase, Text) -> Bool` |
| `duckdb.begin(DuckDatabase) -> Void` |
| `duckdb.commit(DuckDatabase) -> Void` |
| `duckdb.rollback(DuckDatabase) -> Void` |

The guide explains the arguments of these functions: `duckdb.query_one`, `duckdb.query_many`, `duckdb.select_where`, `duckdb.create_table`, `duckdb.matches_table`, `duckdb.select_range`, `duckdb.select_join`, `duckdb.group_count`, `duckdb.query_checked`, `duckdb.query_many_async`, `duckdb.query_checked_async`, `duckdb.execute_typed`, `duckdb.execute_checked`, `duckdb.execute_typed_async`, `duckdb.execute_checked_async`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/sql-engines.html#duckdb).
