---
title: Core modules
description: Opt-in vela.core.* surfaces and the runtime adapter each import pulls into a generated program.
---

# Core modules

Choose an import and follow its link to a complete program. The [package gallery](https://stescobedo92.github.io/vela-packages-io/packages?q=vela.core) lists the functions of each module. The command examples assume [Vela 0.8.0](../examples/#setup).

| Import | Runnable example |
| --- | --- |
| `vela.core`, `vela.core.console` | [Read output and exit codes](../examples/language-lab#control) |
| `vela.core.text`, `vela.core.math`, `vela.core.encoding`, `vela.core.env`, `vela.core.time`, `vela.core.random` | [Transform text, read environment settings and time work](../examples/files-and-processes#message) |
| `vela.core.crypto` | [Verify a message with HMAC](../examples/files-and-processes#message) |
| `vela.core.io`, `vela.core.system` | [Write a report and capture a child process](../examples/files-and-processes#process) |
| `vela.core.json`, `vela.core.yaml` | [Deserialize nested records and collections](../examples/data-formats) |
| `vela.core.date`, `vela.core.uuid` | [Check leap years and round-trip identifiers](../examples/data-formats#streams) |
| `vela.core.bytes`, `vela.core.stream`, `vela.core.simd` | [Read binary data and compute a dot product](../examples/data-formats#streams) |
| `vela.core.xml`, `vela.core.regex` | [Extract fields and handle a failed pattern](../examples/data-formats#streams) |
| `vela.core.ownership` | [Transfer a resource and borrow it for a limited scope](../examples/native-targets#ownership) |
| `vela.core.nuget` | [Call a static .NET method with a pinned dependency](../examples/native-targets#managed) |
| `vela.core.tcp` | [Send and receive a local echo](../examples/network-services#tcp) |
| `vela.core.http` | [Test REST routes, Swagger, controllers and middleware](../examples/http-pipeline) |
| `vela.core.graphql`, `vela.core.grpc` | [Execute a query and call a typed method](../examples/network-services#rpc) |
| `vela.core.di` | [Compare singleton, scoped, transient and keyed services](../examples/network-services#di) |
| `vela.core.sqlite` | [Detect schema drift before writing](../examples/sql-engines#sqlite) |
| `vela.core.duckdb` | [Analyze a batch in memory](../examples/sql-engines#duckdb) |
| `vela.core.postgres` | [Commit, roll back and replay a migration](../examples/sql-engines#postgres) |
| `vela.core.app` | [Write one application for the web, Android and the desktop](../guides/apps) |
| `vela.core.gui` | [Compose desktop windows, tabs and event handlers](../examples/desktop) |
| `vela.concurrent` | [Coordinate tasks with a channel, cancellation and a mutex](../examples/concurrent-pipeline) |

The installer includes eight adapter projects beside the base runtime. Applications, GUI, HTTP (including GraphQL), gRPC, SQLite, PostgreSQL, DuckDB and YAML activate through imports. Dependency injection uses generated factories in the core runtime. See the [standard library](./standard-library) for source packages.

## Failures of the modules {#failures}

Every module reports an expected failure as an exception that `catch VelaRuntimeException` receives, with the line of the program. The [guide to failures](../guides/failures) lists the type of each module, the kinds of `VelaDatabaseException` and what happens when nobody catches a failure.

## Text and files {#text-and-files}

- `io.write_text`, `io.append_text` and `io.write_lines` write UTF-8 without a byte order mark. `io.read_text` accepts a file with or without the mark.
- `json.serialize`, `json.quote`, `json.compact` and `json.pretty` keep the letters of every language. They escape `<`, `>`, `&`, `'` and `"`, so the text is safe inside an HTML page. Emoji are escaped too.
- `print` writes UTF-8 when the output goes to a file or to another program, also on Windows.

## HTTP and Swagger essentials

```vela
http.use_swagger(server, "Orders API", "v1", "Order operations.");
http.describe(server, "GET", "/health", "Health", "Checks health.", "System", "", "{}", false);
http.describe(server, "GET", "/orders", "Orders", "Lists the orders.", "Orders", "", "[]", false);
http.contract<List<Text>>(server, "GET", "/orders", 200);
http.describe_query<Date>(server, "GET", "/orders", "since", "Orders from this day.", false);
```

`http.with_header(response, name, value)` adds a header to the [response of a route](../guides/rest#response-headers). `http.add_header(headers, name, value)` does the same for the headers of a [request](../guides/rest#client-safety-defaults).

Swagger serves `/swagger`, `/swagger/index.html`, and `/swagger/v1/swagger.json`. See [OpenAPI and Swagger](/guides/swagger).

## DI essentials

```vela
let services = di.create_collection();
di.add_singleton<IClock, SystemClock>(services);
di.add_scoped<RequestContext>(services);
let provider = di.build_provider(services, true);
```

Registration is explicit and generic. Resolution uses `get_required`, `try_get`, `get_all`, and keyed variants. See [Dependency injection](/guides/dependency-injection).

## GUI essentials

```vela
let tabs = gui.add_tabs(form, 0, 0, 680, 380);
let page = gui.add_panel(form, "column", 8, 0, 0, 640, 300);
gui.tabs_add(tabs, "Main", page);
```

Panels, group boxes, tabs, and trees are `GuiControl` handles. Use `panel_add` to compose them. See [Desktop GUI](/guides/gui).
