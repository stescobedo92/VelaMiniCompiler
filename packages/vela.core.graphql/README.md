# vela.core.graphql

A typed GraphQL schema from records and enums, with batches and subscriptions.

```vela
include vela.core.graphql as graphql;

record Book {
    title: Text;
}

fn book() -> Book {
    return Book("Ficciones");
}

fn main() -> Void {
    let schema = graphql.create_schema();
    graphql.query<Book>(schema, "book", book);
    print(graphql.execute(schema, "{ book { title } }"));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `graphql.create_schema() -> GraphqlSchema` |
| `graphql.mount(HttpServer, Text, GraphqlSchema) -> Void` |
| `graphql.limits(GraphqlSchema, Int, Int, Int) -> Void` |
| `graphql.introspection(GraphqlSchema, Bool) -> Void` |
| `graphql.on_error(GraphqlSchema, fn(Text, Text) -> Void) -> Void` |
| `graphql.sdl(GraphqlSchema) -> Text` |
| `graphql.execute(GraphqlSchema, Text, Text) -> Text` |
| `graphql.execute(GraphqlSchema, Text) -> Text` |

The guide explains the arguments of these functions: `graphql.query`, `graphql.query_args`, `graphql.mutation`, `graphql.subscription`, `graphql.field`, `graphql.batch`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/graphql.html).
