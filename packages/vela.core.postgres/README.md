# vela.core.postgres

PostgreSQL with typed rows, transactions and migrations.

```vela
include vela.core.postgres as postgres;

fn main() -> Void {
    let db = postgres.open("Host=localhost;Database=shop;Username=shop");
    defer postgres.close(db);
    print(postgres.query(db, "SELECT now()"));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `postgres.begin(PostgresDatabase) -> Void` |
| `postgres.commit(PostgresDatabase) -> Void` |
| `postgres.rollback(PostgresDatabase) -> Void` |
| `postgres.revert(PostgresDatabase, Text) -> Bool` |
| `postgres.open(Text) -> PostgresDatabase` |
| `postgres.execute(PostgresDatabase, Text) -> Int` |
| `postgres.execute_params(PostgresDatabase, Text, List<Text>) -> Int` |
| `postgres.query(PostgresDatabase, Text) -> Text` |
| `postgres.query_params(PostgresDatabase, Text, List<Text>) -> Text` |
| `postgres.migrate_once(Text, Text, Text) -> Bool` |
| `postgres.revert_once(Text, Text, Text) -> Bool` |
| `postgres.migrate(PostgresDatabase, Text) -> Void` |
| `postgres.close(PostgresDatabase) -> Void` |

The guide explains the arguments of these functions: `postgres.query_one`, `postgres.query_many`, `postgres.select_where`, `postgres.create_table`, `postgres.matches_table`, `postgres.select_range`, `postgres.select_join`, `postgres.group_count`, `postgres.query_checked`, `postgres.query_many_async`, `postgres.query_checked_async`, `postgres.execute_typed`, `postgres.execute_checked`, `postgres.execute_typed_async`, `postgres.execute_checked_async`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/sql-engines.html#postgres).
