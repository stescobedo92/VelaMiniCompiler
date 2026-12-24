# vela.std.db.sqlite

Short names for the basic SQLite functions of Vela.

## Functions

| Function | The same as |
|--------------|------------|
| `sqlite_open(path)` | `sqlite.open(path)` |
| `sqlite_execute(db, sql)` | `sqlite.execute(db, sql)` |
| `sqlite_query(db, sql)` | `sqlite.query(db, sql)` |
| `sqlite_migrate(db, dir)` | `sqlite.migrate(db, dir)` |
| `sqlite_close(db)` | `sqlite.close(db)` |

Use `vela.core.sqlite` directly for queries with parameters, typed rows and transactions. Never build SQL with a text that comes from outside.

## Migrations

Place `*.sql` files in a directory. Files are applied in **sorted file-name order**. Applied migrations are tracked in the `_vela_migrations` table.
