---
title: "Typed documents and binary streams"
description: "Validate nested JSON, read service configuration from YAML and test UUIDs, dates, XML, regular expressions and bytes."
---

# Typed documents and binary streams

Open the [0.7.0 sources](./#setup). Run this page from `examples/integration`. The first program reads the `migrations` folder relative to that directory.

~~~sh
cd examples/integration
vela test typed-data.vela
vela run typed-data.vela
~~~

## Round-trip a basket and an attachment {#json}

<<< @/../examples/integration/typed-data.vela

The two tests are `nested_json` and `query_records`. The program runs both and prints `typed data OK`. Trace the second item from input to output.

1. `Basket` embeds a featured `Product`, a list of products and text labels. After deserialization `decoded.products[1].name` must be `Pear`.
2. A null element fails the entire `List<Product>` read. Check `has_value` or use `match` before accessing an optional result from an external source.
3. The attachment carries a UUID, a date and the UTF-8 bytes of `café`. Compare the restored values, then check the [SQLite statements and migrations](./sql-engines#sqlite).

For a request boundary, compare the [Tasks API contracts](../overview/tareas#contratos-de-entrada-y-salida) with [its invalid inputs](../overview/tareas#rechazar-entradas-invalidas).

## Load service configuration {#yaml}

The following is the document embedded in `config.vela`. The example needs no external configuration file.

~~~yaml
service:
  ports: [8080, 8081]
  name: Vela
~~~

~~~sh
vela run config.vela
~~~

<<< @/../examples/integration/config.vela

`get_path` reads the second port as text. `deserialize<Config>` yields an integer at index 1. The example verifies both, then tests a generic envelope, an array, a map, lists and optional values before printing `Vela`.

| Change | Expected behavior |
| --- | --- |
| `ports: [8080, '8081']` | A quoted number fails the integer list. |
| `name: abcdefghijklm` | The name exceeds `@max_length(12)`. |
| `data: 9` | `Envelope<Int>` accepts the missing optional note. |

See [document limits and rejected constructs](../overview/next#yaml) before accepting YAML from others.

## Exercise binary streams and parsers {#streams}

~~~sh
vela test standard-data.vela
~~~

<<< @/../examples/integration/standard-data.vela

- `binary_stream` writes `00 FF 01`, rewinds and reads with a cancellation token. The dot product is `0² + 255² + 1² = 65026`.
- `data_types` round-trips a UUID, accepts February 29 in 2028, rejects it in 2027 and checks the end of a stream.
- `bounded_parsers` extracts an XML element and attribute. Both an invalid regular expression and an XML document with a DTD return an empty option.

Return to the repository root with `cd ../..` before continuing to [resource ownership](./native-targets#ownership).
