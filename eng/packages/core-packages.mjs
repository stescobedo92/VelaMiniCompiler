// Writes packages/vela.core.*, one package with the reference of each module that the compiler contains.
//
//   node eng/packages/core-packages.mjs          writes the packages
//   node eng/packages/core-packages.mjs --check  fails when a package differs from the compiler
import { existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const read = (...path) => readFileSync(join(root, ...path), "utf8").replaceAll("\r\n", "\n");
const site = "https://stescobedo92.github.io/VelaMiniCompiler";
const version = read("VERSION").trim();

// The first version of the compiler with all the functions of a module, when it is not 0.8.0.
const since = { parallel: "0.10.0", secret: "0.9.0", simd: "0.11.0" };

// summary, tags, page of the documentation, example
const modules = {
  app: ["One application for the web, Android and the desktop.", "app, web, android, desktop", "guides/apps", `
enum Action {
    Add,
}

fn update(count: Int, action: Action) -> Int {
    match action {
        case Add { return count + 1; }
    }
}

fn view(count: Int) -> View<Action> {
    return app.column([app.heading("Count: \${count}"), app.button("Add", Action.Add)]);
}

fn main() -> Int {
    return app.run(0, update, view);
}`],
  bytes: ["Binary data: text, hexadecimal, Base64 and slices.", "binary, hex, base64", "examples/data-formats#streams", `
fn main() -> Void {
    let data = bytes.encode("café");
    print(bytes.length(data));
    print(bytes.hex(bytes.slice(data, 0, 3)));
}`],
  console: ["Read lines and passwords, and write to standard output and standard error.", "console, input, output", "reference/core-modules#console", `
fn main() -> Void {
    let name = console.read_line("Name: ");
    if name.has_value {
        console.write_line($"Hello, {name.value}");
    }
}`],
  crypto: ["Passwords, encryption, digests, signatures and random values.", "crypto, password, encryption, hash", "guides/secrets-and-encryption", `
fn main() -> Void {
    let stored = crypto.hash_password("correct horse");
    print(crypto.verify_password("correct horse", stored).valid);

    let key = crypto.create_key();
    let sealed = crypto.encrypt(key, "+52 55 1234 5678", "account.phone:7");
    print(crypto.decrypt(key, sealed, "account.phone:7").has_value);
}`],
  date: ["Calendar dates without a time.", "date, calendar", "guides/date-and-time", `
fn main() -> Void {
    let today = date.today("America/Mexico_City");
    print(date.to_text(date.add_months(today, 1)));
    print(date.days_between(today, date.from_parts(2030, 1, 1)));
}`],
  di: ["Dependency injection with singleton, scoped, transient and keyed services.", "di, architecture", "guides/dependency-injection", `
interface IClock {
    fn now() -> Text;
}

class FixedClock() implements IClock {
    fn now() -> Text {
        return "2026-01-01";
    }
}

fn main() -> Void {
    let services = di.create_collection();
    di.add_singleton<IClock, FixedClock>(services);
    let provider = di.build_provider(services, true);
    print(di.get_required<IClock>(provider).now());
    di.dispose(provider);
}`],
  duckdb: ["Analyze data with DuckDB, in memory or in a file.", "database, sql, analytics", "examples/sql-engines#duckdb", `
fn main() -> Void {
    let db = duckdb.open(":memory:");
    defer duckdb.close(db);
    duckdb.execute(db, "CREATE TABLE sale(amount INTEGER)");
    duckdb.execute(db, "INSERT INTO sale VALUES (3), (4)");
}`],
  encoding: ["Base64, hexadecimal, URL and HTML text.", "encoding, base64, url, html", "reference/core-modules#encoding", `
fn main() -> Void {
    print(encoding.base64_encode("hello"));
    print(encoding.url_encode("café & té"));
    print(encoding.html_encode("<b>hello</b>"));
}`],
  env: ["Environment variables, arguments and the current directory.", "environment, arguments", "examples/files-and-processes#message", `
fn main() -> Void {
    print(env.get_or("APP_MODE", "development"));
    print(env.argument_count());
}`],
  graphql: ["A typed GraphQL schema from records and enums, with batches and subscriptions.", "graphql, api, web", "guides/graphql", `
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
}`],
  grpc: ["Typed gRPC services and clients from records and enums.", "grpc, protobuf, api", "guides/grpc", `
record Question {
    text: Text;
}

record Answer {
    text: Text;
}

fn reply(question: Question) -> Answer {
    return Answer("You said " + question.text);
}

fn main() -> Void {
    let server = grpc.create_server("127.0.0.1", 0);
    grpc.unary<Question, Answer>(server, "demo.v1.Echo/Say", reply);
    print(grpc.proto(server, "demo.v1"));
}`],
  gui: ["Desktop windows, controls and dialogs.", "desktop, gui, windows", "guides/gui", `
fn main() -> Int {
    let form = gui.create_form("Greeting", 320, 160);
    let button = gui.add_button(form, "Say hello", 20, 20, 120, 32);
    gui.on_click(button, fn() -> Void {
        gui.set_text(button, "Hello!");
    });
    gui.show(form);
    return 0;
}`],
  http: ["REST servers with JWT, roles, CORS, OpenAPI, TLS and WebSockets.", "http, rest, api, web", "guides/rest", `
fn main() -> Int {
    let server = http.create_server("127.0.0.1", 8080);
    http.get(server, "/health", fn() -> Text {
        return "{\\"status\\":\\"ok\\"}";
    });
    return http.run(server);
}`],
  io: ["Files and directories.", "files, directories", "examples/files-and-processes#process", `
fn main() -> Void {
    let folder = io.temporary_directory();
    let path = io.child(folder, "note.txt");
    if path.has_value {
        io.write_text_atomic(path.value, "first line");
        print(io.read_text(path.value));
    }
    print(io.child(folder, "../note.txt").has_value);
}`],
  json: ["Read, write and check JSON.", "json, serialization", "examples/data-formats", `
record Point {
    x: Int;
    y: Int;
}

fn main() -> Void {
    let text = json.serialize(Point(1, 2));
    let point = json.deserialize<Point>(text);
    if point.has_value {
        print(point.value.y);
    }
}`],
  math: ["Rounding, roots, logarithms and trigonometry with checked results.", "math", "guides/text-and-numbers#rounding", `
fn main() -> Void {
    print(math.clamp(12, 0, 10));
    print(math.round(2.345m, 2));
    print(math.sqrt(2.0));
}`, [["abs", "(T) -> T"], ["min", "(T, T) -> T"], ["max", "(T, T) -> T"], ["clamp", "(T, T, T) -> T"], ["sqrt", "(Double) -> Double"], ["pow", "(Double, Double) -> Double"],
    ["round", ["(T) -> T", "(T, Int) -> T"]], ["round_even", ["(T) -> T", "(T, Int) -> T"]], ["floor", "(T) -> T"], ["ceil", "(T) -> T"], ["truncate", "(T) -> T"],
    ["sin", "(Double) -> Double"], ["cos", "(Double) -> Double"], ["tan", "(Double) -> Double"], ["asin", "(Double) -> Double"], ["acos", "(Double) -> Double"], ["atan", "(Double) -> Double"],
    ["atan2", "(Double, Double) -> Double"], ["exp", "(Double) -> Double"], ["log", "(Double) -> Double"], ["log2", "(Double) -> Double"], ["log10", "(Double) -> Double"], ["pi", "() -> Double"]]],
  nuget: ["Call a static method of a .NET package.", "nuget, dotnet, interop", "examples/native-targets#managed", `
// vela.toml needs the package under [nuget], and the first build writes a lock file.
fn plural(word: Text) -> Text {
    return nuget.call<Text>("Humanizer.Core", "Humanizer.InflectorExtensions.Pluralize", word, true);
}`, [["call", "<T>(package: Text, method: Text, arguments...) -> T"]]],
  ownership: ["Move a resource and lend it for a limited time.", "ownership, resources", "examples/native-targets#ownership", `
record Snapshot {
    units: Int;
}

fn main() -> Void {
    let snapshot = ownership.own(Snapshot(7));
    let view = ownership.borrow(snapshot);
    print(view.units);
}`],
  parallel: ["Loops, sums and sorts on all the cores of the processor.", "parallel, performance, concurrency", "guides/parallel", `
fn main() -> Void {
    let squares = parallel.map(0..1000, fn(i: Int) -> Int { return i * i; });
    print(parallel.sum(squares, fn(value: Int) -> Int { return value; }));
}`, [["for_each", "(items, fn(T) -> Void) -> Void"], ["map", ["(range or Array<T>, fn(T) -> R) -> Array<R>", "(List<T>, fn(T) -> R) -> List<R>"]], ["sum", "(items, fn(T) -> Number) -> Number"],
    ["reduce", "(items, R, fn(T) -> R, fn(R, R) -> R) -> R"], ["sort", ["(List<T>) -> Void", "(Array<T>) -> Void"]], ["sort_by", "(List<T>, fn(T) -> Key) -> Void"],
    ["sort_with", "(List<T>, fn(T, T) -> Int) -> Void"], ["cores", "() -> Int"]]],
  postgres: ["PostgreSQL with typed rows, transactions and migrations.", "database, sql, postgresql", "examples/sql-engines#postgres", `
fn main() -> Void {
    let db = postgres.open("Host=localhost;Database=shop;Username=shop");
    defer postgres.close(db);
    print(postgres.query(db, "SELECT now()"));
}`],
  random: ["Random numbers. Use vela.core.crypto for secrets.", "random", "examples/files-and-processes#message", `
fn main() -> Void {
    print(random.next_int(1, 7));
}`],
  regex: ["Regular expressions with a time limit.", "regex, text", "examples/data-formats#streams", `
fn main() -> Void {
    let result = regex.matches("INV-42", "^INV-[0-9]+$");
    print(result.has_value && result.value);
}`],
  secret: ["Values that never appear in the output, in logs or in JSON.", "secret, configuration, security", "guides/secrets-and-encryption", `
fn main() -> Void {
    let password = secret.from_env("DATABASE_PASSWORD");
    print(password);
    print(secret.reveal(password) != "");
}`],
  simd: ["Compute four numbers at a time in images, statistics and simulations.", "simd, vector, performance, math", "guides/simd", `
fn main() -> Void {
    let prices = simd.of(10.0, 20.0, 30.0, 40.0);
    print(simd.sum(prices * 1.16 + 5.0));
    print(simd.largest([3.5, 8.0, 1.25]).value);
}`],
  sqlite: ["SQLite with typed rows, transactions and migrations.", "database, sql, sqlite", "examples/sql-engines#sqlite", `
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
}`],
  stream: ["Read and write binary streams in memory or in files.", "stream, binary, files", "examples/data-formats#streams", `
include vela.core.bytes as bytes;

fn main() -> Void {
    let memory = stream.memory();
    defer stream.close(memory);
    stream.write(memory, bytes.encode("hello"));
    stream.rewind(memory);
    print(bytes.length(stream.read(memory, 16)));
}`],
  system: ["Run programs and read their output.", "process, system", "examples/files-and-processes#process", `
fn main() -> Void {
    print(system.process_id());
    print(system.which("git").has_value);
}`],
  tcp: ["TCP connections, with cancellation.", "tcp, network", "examples/network-services#tcp", `
fn main() -> Void {
    let connection = tcp.connect("127.0.0.1", 7000, 1000);
    defer tcp.close(connection);
    tcp.send_text(connection, "ping");
    print(tcp.receive_text(connection, 1024));
}`],
  text: ["Search, cut, join and convert text.", "text, strings", "guides/text-and-numbers", `
fn main() -> Void {
    print(text.trim("  Vela  "));
    print(text.try_parse_int("42").value_or(0) + 1);
    let names = text.split("Eva,Ana", ",");
    names.sort();
    print(text.join(names, " and "));
}`],
  time: ["Exact moments, time zones and measurements of elapsed time.", "time, clock, time-zone", "guides/date-and-time", `
fn main() -> Void {
    let now = time.now();
    print(time.format(now, "yyyy-MM-dd HH:mm", "America/Mexico_City"));
    print(now < time.add_days(now, 1));

    let start = time.monotonic_ticks();
    print(time.elapsed_milliseconds(start, time.monotonic_ticks()));
}`],
  uuid: ["Create and read unique identifiers.", "uuid, identifiers", "examples/data-formats#streams", `
fn main() -> Void {
    print(uuid.to_text(uuid.generate()));
    print(uuid.parse("not an identifier").has_value);
}`],
  xml: ["Read elements and attributes of XML.", "xml", "examples/data-formats#streams", `
fn main() -> Void {
    let id = xml.element("<order><id>43</id></order>", "id");
    if id.has_value {
        print(id.value);
    }
}`],
  yaml: ["Read YAML into records, lists and maps.", "yaml, configuration", "examples/data-formats", `
record Service {
    name: Text;
    replicas: Int;
}

fn main() -> Void {
    let service = yaml.deserialize<Service>("name: api\\nreplicas: 2\\n");
    if service.has_value {
        print(service.value.replicas);
    }
}`],
};

const emitter = join(root, "src", "Vela.Backend");
const sources = readdirSync(emitter).filter((name) => /^CSharpEmitter.*\.cs$/.test(name)).sort()
  .map((name) => read("src", "Vela.Backend", name));
const known = [...sources.join("\n").match(/CoreModules = new[^{]*\{([^}]*)\}/)[1].matchAll(/"vela\.core\.(\w+)"/g)].map((match) => match[1]).sort();
const problems = [
  ...known.filter((name) => !modules[name]).map((name) => `vela.core.${name} needs a description in eng/packages/core-packages.mjs.`),
  ...Object.keys(modules).filter((name) => !known.includes(name)).map((name) => `The compiler has no module vela.core.${name}.`),
];

/** Reads one C# expression that describes a type, and returns its name in Vela and the position after it. */
function typeAt(code, at, locals) {
  const rest = code.slice(at);
  let match;
  if ((match = /^VelaType\.(\w+)/.exec(rest))) {
    return [match[1] === "Unit" ? "Void" : match[1], at + match[0].length];
  }
  if ((match = /^new(?: VelaType)?\("(\w+)", /.exec(rest))) {
    const [types, end] = listAt(code, at + match[0].length, locals);
    return [`${match[1]}<${types.join(", ")}>`, end + 1];
  }
  if ((match = /^CreateFunctionType\(/.exec(rest))) {
    const [types, end] = listAt(code, at + match[0].length, locals);
    const [result, last] = typeAt(code, end + 2, locals);
    return [`fn(${types.join(", ")}) -> ${result}`, last + 1];
  }
  if ((match = /^arguments\[0\]\.Type/.exec(rest))) {
    return ["T", at + match[0].length];
  }
  if ((match = /^(\w+)/.exec(rest)) && locals[match[1]]) {
    return [typeAt(locals[match[1]], 0, {})[0], at + match[0].length];
  }
  throw new Error(`Unknown type: ${rest.slice(0, 80)}`);
}

function listAt(code, at, locals) {
  const types = [];
  if (code[at] !== "[") throw new Error(`Expected a list: ${code.slice(at, at + 80)}`);
  at++;
  while (code[at] !== "]") {
    const [type, end] = typeAt(code, at, locals);
    types.push(type);
    at = code.startsWith(", ", end) ? end + 2 : end;
  }
  return [types, at + 1];
}

function signature(body, locals) {
  const text = body.slice(0, 2000).replace(/\s+/g, " ");
  const code = text.replace(/^(?:Emit(?:Core|Located)Function\(call, operation, arguments|EmitDiSimple\(call, operation, scope), /, "");
  if (code === text) return null;
  try {
    const [result, end] = typeAt(code, 0, locals);
    return `(${listAt(code, end + 2, locals)[0].join(", ")}) -> ${result}`;
  } catch {
    return null; // The types depend on the call, so the guide explains them.
  }
}

/** The functions of each module, in the order of the compiler. A function without a fixed signature has a null one. */
function functions() {
  const found = Object.fromEntries(known.map((name) => [name, new Map()]));
  const add = (module, names, body, locals) => {
    for (const [, name] of names.matchAll(/"(\w+)"/g)) {
      const list = found[module].get(name) ?? [];
      const value = signature(body, locals);
      if (!list.includes(value)) list.push(value);
      found[module].set(name, list);
    }
  };
  const arm = /^ +((?:"\w+"(?: or )?)+)(?: when [^=]+(?:==[^=]+)?)? =>\s+/gm;
  for (const source of sources) {
    for (const method of source.split(/\n    (?=private |public |internal |\/\/\/ <summary>)/)) {
      const module = /ReportUnknownCoreOperation\(\w+, "vela\.core\.(\w+)"\)/.exec(method)?.[1];
      if (module) {
        const locals = Object.fromEntries([...method.matchAll(/var (\w+) = (new VelaType\(.*\));/g)].map((match) => [match[1], match[2]]));
        const start = method.search(/operation\.Text switch|member\.Member\.Text switch/);
        for (const match of method.slice(start).matchAll(arm)) {
          add(module, match[1], method.slice(start + match.index + match[0].length), locals);
        }
      }
      for (const match of method.matchAll(/\("vela\.core\.(\w+)", ((?:"\w+"(?: or )?)+)\)(?: when [^=]+==[^=]+)? =>\s+/g)) {
        add(match[1], match[2], method.slice(match.index + match[0].length), {});
      }
    }
  }
  return found;
}

const all = functions();
const files = new Map();
for (const name of known.filter((item) => modules[item])) {
  const [summary, tags, page, example, fixed] = modules[name];
  const operations = fixed ? new Map(fixed.map(([key, value]) => [key, [value].flat()])) : all[name];
  if (operations.size === 0) problems.push(`No functions found for vela.core.${name}.`);
  if (!/^[\w.+#-]+(, [\w.+#-]+)*$/.test(tags)) problems.push(`vela package pack refuses the tags of vela.core.${name}: ${tags}.`);
  const code = (text) => "`" + text.replaceAll("|", "\\|") + "`";
  const typed = [...operations].flatMap(([key, list]) => list.filter(Boolean).map((value) => `| ${code(name + "." + key + value)} |`));
  const other = [...operations].filter(([, list]) => list.includes(null)).map(([key]) => code(`${name}.${key}`));
  const body = example.trim();
  const extra = body.startsWith("include ") ? "" : "\n";
  files.set(`packages/vela.core.${name}/vela.toml`, `[package]
name = "vela.core.${name}"
version = "${version}"
kind = "source-library"
summary = "${summary}"
authors = "Vela"
license = "Apache-2.0"
tags = "core, ${tags}"
documentation_url = "${site}/${page.replace(/^([^#]*[^#/])(#|$)/, "$1.html$2")}"
repository_url = "https://github.com/stescobedo92/VelaMiniCompiler"
readme = "README.md"
`);
  files.set(`packages/vela.core.${name}/src/lib.vela`, `// The compiler contains vela.core.${name}. This package adds its reference to a project and has no code.\n`);
  files.set(`packages/vela.core.${name}/README.md`, `# vela.core.${name}

${summary}

\`\`\`vela
include vela.core.${name} as ${name};
${extra}${body}
\`\`\`

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela ${version} and no code. Installing it changes nothing in your program. It needs Vela ${since[name] ?? "0.8.0"} or later.

## Functions

${typed.length ? `| Function |\n| --- |\n${typed.join("\n")}\n` : ""}${typed.length && other.length ? "\n" : ""}${other.length ? `The guide explains the arguments of these functions: ${other.join(", ")}.\n` : ""}
Read the [guide with complete examples](${site}/${page.replace(/^([^#]*[^#/])(#|$)/, "$1.html$2")}).
`);
}

if (problems.length === 0 && process.argv.includes("--check")) {
  for (const [path, content] of files) {
    if (!existsSync(join(root, path)) || read(path) !== content) problems.push(`${path} is out of date. Run: node eng/packages/core-packages.mjs`);
  }
}
if (problems.length > 0) {
  console.error(problems.join("\n"));
  process.exit(1);
}
if (!process.argv.includes("--check")) {
  for (const [path, content] of files) {
    mkdirSync(dirname(join(root, path)), { recursive: true });
    writeFileSync(join(root, path), content);
  }
}
const total = known.reduce((sum, name) => sum + (modules[name][4]?.length ?? all[name].size), 0);
console.log(`${known.length} core packages, ${total} functions, version ${version}.`);
