---
title: Core modules
description: Opt-in vela.core.* surfaces and the runtime adapter each import pulls into a generated program.
---

# Core modules

Choose an import and follow its link to a complete program. The [package gallery](https://stescobedo92.github.io/vela-packages-io/packages?q=vela.core) lists the functions of each module. The command examples assume [Vela 0.14.0](../examples/#setup).

| Import | Runnable example |
| --- | --- |
| `vela.core`, `vela.core.console` | [Read output and exit codes](../examples/language-lab#control), and [read what a person writes](#console) |
| `vela.core.text`, `vela.core.math`, `vela.core.encoding`, `vela.core.env`, `vela.core.random` | [Transform text, read environment settings and measure time](../examples/files-and-processes#message) |
| `vela.core.crypto`, `vela.core.secret` | [Store passwords, encrypt values and hide secrets](../guides/secrets-and-encryption) |
| `vela.core.json` | [Write and read records as JSON](../guides/json) |
| `vela.core.time`, `vela.core.date` | [Work with moments, time zones and dates](../guides/date-and-time) |
| `vela.core.io`, `vela.core.system` | [Write a report and capture a child process](../examples/files-and-processes#process) |
| `vela.core.json`, `vela.core.yaml` | [Deserialize nested records and collections](../examples/data-formats) |
| `vela.core.uuid` | [Round-trip identifiers](../examples/data-formats#streams) |
| `vela.core.bytes`, `vela.core.stream` | [Read binary data](../examples/data-formats#streams) |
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
| `vela.core.parallel` | [Run loops, sums and sorts on several cores](../guides/parallel) |
| `vela.core.simd` | [Compute four numbers at a time in images, statistics and simulations](../guides/simd) |
| `vela.concurrent` | [Coordinate tasks with a channel, cancellation and a mutex](../examples/concurrent-pipeline) |

The installer includes eight adapter projects beside the base runtime. Applications, GUI, HTTP (including GraphQL), gRPC, SQLite, PostgreSQL, DuckDB and YAML activate through imports. Dependency injection uses generated factories in the core runtime. See the [standard library](./standard-library) for source packages.

## Failures of the modules {#failures}

Every module reports an expected failure as an exception that `catch VelaRuntimeException` receives, with the line of the program. The [guide to failures](../guides/failures) lists the type of each module, the kinds of `VelaDatabaseException` and what happens when nobody catches a failure.

## Text and files {#text-and-files}

- `io.write_text`, `io.append_text` and `io.write_lines` write UTF-8 without a byte order mark. `io.read_text` accepts a file with or without the mark.
- `json.serialize`, `json.quote`, `json.compact` and `json.pretty` keep the letters of every language. They escape `<`, `>`, `&`, `'` and `"`, so the text is safe inside an HTML page. Emoji are escaped too.
- `print` writes UTF-8 when the output goes to a file or to another program, also on Windows.
- `io.read_bytes` and `io.write_bytes` read and write a binary file.
- `io.write_text_atomic` and `io.write_bytes_atomic` replace a file in one step. Another program sees the old content or the new one, never a part, also when the computer stops in the middle. After a failure the old file is still there. The new file takes the permissions of the folder on Windows, and keeps those of the old file on Linux and macOS. Windows cannot replace a file that another program has open, so the write waits up to one second and then raises `VelaIoException`.
- `io.list_all_files(folder)` gives the files of a folder and of the folders inside it, in order. It does not enter a linked folder.
- `io.modified_at(path)` gives the [instant](../guides/date-and-time#instants) of the last change.
- On Linux and macOS only the current user can open the results of `io.temporary_file` and `io.temporary_directory`.

### A name from another person {#child}

Never join a folder with a name that comes from a request. `io.child(folder, name)` gives the path only when it stays in the folder:

```vela
fn read_upload(folder: Text, name: Text) -> Bytes? {
    let path = io.child(folder, name);
    if !path.has_value || !io.exists(path.value) {
        return none<Bytes>();
    }
    return some<Bytes>(io.read_bytes(path.value));
}
```

It gives nothing for `..`, an absolute path, a drive, and a link that leaves the folder. On Windows it also rejects the names that Windows reads in another way, such as `CON`, `a.txt:hidden` and a name with a dot at its end. The file does not need to exist.

The answer is right when you call it. If another person can create links inside the folder, that person can still change it before the program opens the file.

## Read from the console {#console}

```vela
let user = console.read_line("User: ");
let password = console.read_password("Password: ");
if user.has_value && password.has_value {
    print($"{user.value} wrote {text.length(password.value)} characters");
}
```

- `console.read_line(prompt)` reads one line, without the line break. At the end of the input it gives nothing.
- `console.read_password(prompt)` does not show what the person writes. When the input comes from a file or from another program, it reads a normal line.
- `console.read_all()` reads the rest of the input.
- The prompt goes to standard error, so it does not mix with the results when the output goes to a file.
- The input is UTF-8 when it comes from a file or from another program, also on Windows.

## Output to a file or to another program {#output}

In a terminal each line appears at once. When the output goes to a file or to another program, as in `app > log.txt` or `app | sort`, the lines that come together share a write, so printing many of them is several times faster.

- **In time.** The first 32 texts of every 10 milliseconds do not wait. The next ones go out about a millisecond later, also when the program prints nothing more, so a service can write its log this way.
- **In order.** The lines that wait go out before the program writes to standard error, reads the input, starts another process or calls a [native library](../guides/native-interop). A file that receives both outputs has them in the order of the program. If a pipe is full for half a second, because its reader is paused or very slow, a new process, a native call or `read_all` no longer waits for the lines that another thread printed. After an `await`, a task can continue in another thread.
- **Whole.** The lines of several tasks do not mix. When several programs share a pipe on Linux, a line of up to 4,096 bytes arrives whole, and on macOS one of up to 512.
- **Complete.** They also go out when the program ends: after `main`, after a failure that nobody catches, and when it receives Ctrl+C, `SIGTERM` or `SIGQUIT`. A program does not end while the reader of its output is paused, as `less` does, because its lines would be lost. A signal waits half a second at most.
- **With its failures.** When a write fails, for example because the disk is full, a later `print`, question, process or native call of the thread that printed the lost text raises the failure. If there is none, the program writes the failure to standard error at the end and its exit code is 1. Tasks share threads, so one can hear of the lost text of another. For this reason the program also tells such a failure at the end, with exit code 1, when a task caught it.

The lines that wait are lost if the process ends at once:

- something ends it by force, as `kill -9`, the Task Manager of Windows, a power cut and `vela run` when you press Ctrl+C do;
- it receives another signal, such as `SIGHUP` when its terminal closes on Linux and macOS;
- it crashes inside a native library;
- it runs out of stack, because of a recursion without end that does not print, in a program compiled by `vela build`.

These are the lines of about the last millisecond, 16,384 characters at most, and only when the program was printing many. Windows 10 before the version 1803 and Windows Server 2016 or earlier do not have a precise timer, and there a line can wait up to 16 milliseconds. Until 0.14 each line went out before the next instruction.

A NuGet package that uses `Console.Out` follows the same rules. One that opens the standard output by itself can write before the lines that wait.

## Encodings {#encoding}

| Function | Result |
| --- | --- |
| `encoding.url_encode(text)`, `encoding.url_decode(text)` | One part of a URL. `caf%C3%A9%20%26` is `café &`. A `+` stays a `+` |
| `encoding.html_encode(text)` | Text that is safe between the tags of a page and inside an attribute with quotation marks. The letters of every language stay |
| `bytes.to_base64(data)`, `bytes.from_base64(text)` | Standard Base64 |
| `bytes.to_base64_url(data)`, `bytes.from_base64_url(text)` | Base64 for a URL, without padding |
| `bytes.encode(text)`, `bytes.decode(data)` | The UTF-8 bytes of a text, and the text of the bytes |
| `bytes.concat(left, right)` | Both, one after the other |

The functions that read bytes give nothing when the input is not valid. `encoding.url_decode` raises `VelaFormatException`.

## Text functions {#text}

Every comparison is ordinal and every format is the same on all computers. Positions and lengths count UTF-16 units. A wrong argument raises `VelaFormatException`, and a position outside the text raises `VelaIndexOutOfRangeException`.

| Function | Result | Notes |
| --- | --- | --- |
| `length(text)` | `Int` | UTF-16 units |
| `code_at(text, index)` | `Int` | The UTF-16 unit of a position, from 0 to 65535 |
| `index_of(text, part)`, `last_index_of(text, part)` | `Int?` | Without value when the part is not there |
| `contains`, `starts_with`, `ends_with` | `Bool` | |
| `split(text, separator)` | `List<Text>` | Keeps the empty parts. The separator cannot be empty |
| `lines(text)` | `List<Text>` | Accepts `\n`, `\r\n` and `\r`. The last line break does not add an empty line |
| `join(parts, separator)` | `Text` | Creates the text once, with its exact length |
| `replace(text, search, replacement)` | `Text` | Replaces every occurrence |
| `slice(text, start, count)`, `repeat(text, count)` | `Text` | |
| `trim`, `trim_start`, `trim_end` | `Text` | |
| `pad_left(text, width, fill)`, `pad_right(text, width, fill)` | `Text` | `fill` is one character, and a space when it is missing |
| `format_decimal(value, decimals)`, `format_double(value, decimals)` | `Text` | Always a dot and that many decimals. Halves move away from zero |
| `from_int`, `from_decimal` | `Text` | `from_decimal` keeps the final zeros |
| `try_parse_int`, `try_parse_long`, `try_parse_double`, `try_parse_decimal` | `T?` | |
| `builder()` | `TextBuilder` | See below |

A `TextBuilder` creates a long text from many parts without copying the previous ones. It has `append(text)`, `append_int(number)`, `append_char(code)`, `append_line(text)`, `clear()`, `to_text()` and the value `length`. `append_char` accepts a Unicode code point, and also one UTF-16 unit of `code_at`. `append_line` ends the line with `\n` on every system.

```vela
let output = text.builder();
for index in 1..4 {
    output.append("row ");
    output.append_int(index);
    output.append_line("");
}
print(output.to_text());
```

## Math functions {#math}

| Function | Type of the result | Notes |
| --- | --- | --- |
| `round(value, decimals)` | Double, Float, Decimal | Halves move away from zero: `round(2.5)` is 3. `decimals` is 0 when it is missing |
| `round_even(value, decimals)` | Double, Float, Decimal | Halves move to the even number: `round_even(2.5)` is 2 |
| `floor`, `ceil`, `truncate` | Double, Float, Decimal | The result has the type of the number |
| `sqrt`, `pow`, `exp`, `log`, `log2`, `log10` | Double | `log` is the natural logarithm |
| `sin`, `cos`, `tan`, `asin`, `acos`, `atan`, `atan2(y, x)` | Double | Angles in radians |
| `pi()` | Double | |

A result that is not a finite number raises `VelaOverflowException`. An argument without a real result, such as `log(0.0)` or `asin(2.0)`, raises `VelaArithmeticException`. The functions with a `Double` result accept any number. `round`, `floor`, `ceil` and `truncate` reject a whole number, because the division that comes before has already lost the decimals: write `math.round(Double(total) / 3.0)`.

The [guide to text and numbers](../guides/text-and-numbers) has complete programs.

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
