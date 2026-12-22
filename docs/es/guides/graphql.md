---
title: "GraphQL"
description: "Monta un esquema en un servidor HTTP."
---

# GraphQL

[Ejecuta una consulta GraphQL local completa](../examples/network-services#rpc).

Combina `vela.core.graphql` con `vela.core.http`. El ejecutor admite un subconjunto reducido de consultas, entre ellas `{ hello }` y `{ echo(text: "hi") }`.

```vela
include vela.core.http as http;
include vela.core.graphql as gql;

fn main() -> Int {
    let schema = gql.create_schema();
    gql.query(schema, "hello", fn() -> Text { return "\"world\""; });
    let server = http.create_server("127.0.0.1", 8080);
    gql.mount(server, "/graphql", schema);
    return http.run(server);
}
```

Envía este JSON por POST a la ruta configurada.

```json
{"query":"{ hello }"}
```

El servidor devuelve un objeto con esta forma.

```json
{"data":{"hello":"world"}}
```

Los resolutores de campos deben devolver literales JSON, como cadenas entre comillas, objetos o números.
