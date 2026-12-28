---
title: Changelog
description: What changed in each Vela release.
---

# Changelog

## 0.14.0 {#v0-14-0}

**Faster checksums, graphs and functions.** Compile your program again. In the [comparison with other languages](../overview/performance#from-0-13), computing a CRC-32 takes 72% less time, calling a function that a program receives takes 50% less and visiting a graph takes 29% less.

- A loop that computes a CRC with a table does eight steps at a time.
- A sum of whole numbers, or of what a function returns, computes two results at a time.
- A list of lists that does not leave its function contains the elements of the inner lists, and not a reference to each one.
- An array or a list of numbers that each iteration of a loop creates again uses the memory of the iteration before.
- Multiplying very small matrices, up to 7 × 7, takes about 18% less time than in 0.13. In 0.13 it took more than in 0.12.

Use the [performance guide](../guides/performance-tuning) to profile CPU, allocations and garbage collection, inspect compiler decisions and compare builds. The compiler can reserve collections, fuse integer sums and turn direct tail calls into jumps.

New options include [shared and compact collections](../language/collections#storage), [cancellable HTTP requests](../guides/rest#async-client), [public GET caching](../guides/rest#server-load), [SQLite batches](../guides/data#batches) and [deferred views](../guides/apps#rendering).

**Check your programs that send a body to an address that redirects.** The HTTP client no longer sends the body to another scheme, host or port. It raises `VelaNetworkException`. See [how to follow such a redirect](../guides/rest#client-safety-defaults).

**Fixed:**

- A loop that fills an array of `Double` could give wrong numbers. It happened when its body used a variable and then declared another one with the same name, as in `let y = a[i] * k; let k = 8;`.
- A loop could continue after an overflow, or stop with an error of .NET after a division by zero. It happened when its variable had the name of its own bound, as in `for n in 0..n`.

## 0.13.0 {#v0-13-0}

**Faster loops over numbers.** Compile your program again. In the [comparison with other languages](../overview/performance#from-0-12), comparing two sequences takes 56% less time, multiplying two matrices takes 38% less, an image of the Mandelbrot set takes 36% less and a sum of divisions takes 30% less.

- A loop that adds rows to the same result does four iterations at once.
- A sum of divisions or square roots computes them two at a time and adds them in the order of your code, so the result has the same digits.
- A loop that takes the smallest or largest of several `Int`, and uses the result of the iteration before, computes four at a time.
- A `while` of `Double` operations inside a `for` advances two iterations of the `for` together.

A failure has the same message, the same line and the same values in the arrays as before.

**Fixed:**

- A program could continue after an `Int` that was too large. It happened in a loop that changes an array, when no index used the `let` with that number, as in `let _k = i + 2147483600;`. Now the program raises the overflow in that iteration.
- `vela build` rejected a valid program with the error `CS0128`. It happened when an element changed with the result of a short function, and both used the same computed index, as in `c[i * w + j] *= price(b, i * w + j)`.
- A warning inside a loop, such as the one of an unused variable, made that loop slower.

## 0.12.0 {#v0-12-0}

**Faster loops over objects, graphs and functions.** Compile your program again. In the [comparison with other languages](../overview/performance#from-0-11), visiting a graph takes 39% less time, a simulation of objects takes 32% less and calling a function that a program receives takes 21% less.

- A loop that changes the `Double` fields of the objects of a list checks the results of 64 iterations at once. A failure has the same message, the same line and the same values in the objects as before.
- A loop that takes the number of a list from another list, as the visit of a graph does, asks the memory for the next lists before it needs them.
- A sum in a loop has no check when its largest possible result fits in the type of the variable.

**Fixed:** `vela build` rejected a valid program that assigned a field to itself, such as `p.x = p.x`, with the error `CS1717`.

## 0.11.0 {#v0-11-0}

**Faster lists of records and texts.** Compile your program again. In the [comparison with other languages](../overview/performance#from-0-10), sorting 500,000 records takes 46% less time and reading a text of 200,000 lines takes 53% less.

- A list, an array or a map contains the fields of a small record, and not a reference to an object. A small record has up to four fields and 32 bytes.
- `text.split`, `text.lines`, `text.slice` and `text.trim` do not copy the text when your program only reads the part.
- `counts[word] = counts.get_or(word, 0) + 1` and `counts[word] += 1` search the key once.

**Four numbers at a time.** [`vela.core.simd`](../guides/simd) uses the vector instructions of the processor in images, statistics and simulations.

```vela
let total = simd.of(10.0, 20.0, 30.0, 40.0) * 1.16 + 5.0;
let highest = simd.largest(temperatures);
```

A Mandelbrot image takes 3 times less with `Double4`, and 21 times less if 8 cores also divide it. The result is the same on every computer.

**Check your programs that change the same list from several tasks.** This was already a mistake, but until 0.10 a record that you read from the list was always complete. Now it can have fields of two writes. Use a [`Mutex` or a `Channel`](../language/specification#memory). A record in a variable or in a field of a class is still complete.

## 0.10.0 {#v0-10-0}

**Use all the cores.** [`vela.core.parallel`](../guides/parallel) divides loops, sums and sorts between the cores of the processor. In the [test program](../guides/parallel#speed), five tests are from 4 to 13 times faster on a processor with 24 threads.

```vela
let income = parallel.sum(sales, fn(sale: Sale) -> Long { return sale.cents; });
```

The compiler rejects a loop whose iterations change the same variable, collection or object (`VEL3054`). Before the first iteration, the program checks that the objects that the loop changes are different ones.

**Structs inside lists.** `points[0].x = 4`, `points[0].x += 1` and `points[0].move(4)` change the element of a list or an array.

**Check your programs that call a method of a struct in a list.** Until 0.9.1, `points[0].move(4)` changed a copy without a warning. Now it changes the element. A change that only a copy would receive, such as the one of the variable of a `for`, is an error (`VEL3031`).

**Corrections.** The value of a class field can call a function of the program. Before, the build ended with a C# error.

Programs of one core take the same time as with 0.9.1.

## 0.9.1 {#v0-9-1}

**Faster sorts and loops.** Compile your program again. The language and the libraries do not change.

- `sort_with` reads the numbers that your function compares once, and sorts those numbers. 500,000 records take 38% less time in the [comparison with other languages](../overview/performance#patch).
- `sort_by` does the same with numbers, dates and moments.
- A loop over an array of whole numbers that reads the element before, such as `row[j - 1]`, takes up to 41% less time in the same comparison.

If you come from 0.8, read first the changes of 0.9.0.

## 0.9.0 {#v0-9-0}

**Read this if you have an HTTP server with filters.** `http.middleware` runs before every answer. In 0.8 it did not run for `http.get`, `http.post`, `http.put`, `http.delete`, Swagger, WebSockets or paths without a route, so a filter that refused everybody still let `/admin` answer. A filter that asks for a session now also asks for it in `/swagger`:

```vela
if request.path == "/swagger" || text.starts_with(request.path, "/swagger/") {
    return none<HttpResponse>();
}
```

Vela has the **Apache 2.0** licence.

**Faster programs.** The compiler has an optimizer, and every check of the language stays. In 17 programs that 0.8.1 also compiles, the time is 58% shorter on average. Lists of numbers are sorted up to 10 times faster, JSON is read in about half the time, and an HTTP server answers 9% to 35% more requests each second. [Compare Vela with C++, Rust, Go and C#](../overview/performance), also where it is slower. Native programs are up to 25% larger, and `vela build --optimize size` prefers size.

**Failures that you can catch.** A file that does not exist, a refused connection and a wrong argument are [Vela exceptions](../guides/failures). `VelaContractException` is now `VelaAssertionException`, and a database error is a `VelaDatabaseException` with the same kinds in the three engines. A failure that nobody catches prints one line and ends with exit code 1.

**A larger core library.** [Text, numbers and rounding](../guides/text-and-numbers), [dates, moments and time zones](../guides/date-and-time), lists with `sort_by`, `map`, `filter` and `sum`, maps with `get_or`, sets with `union`, binary files, atomic writes, and `console.read_line`.

**JSON and databases.** Records can have [optional fields, enums, maps and themselves](../guides/json), and `json.read<T>` says what is wrong and where. An optional field is a [column that can be null](../guides/data#null) in SQLite, PostgreSQL and DuckDB.

**Security.** [Passwords, encryption and secrets](../guides/secrets-and-encryption) are in the core library. A server can [limit each client by path, run behind a proxy and protect browsers](../guides/protect-api#limits). `/health/live` and `/health/ready` answer without a token. The HTTP client does not keep cookies, because it could send the session of one user in the request of another one.

**Language.** Methods can be generic, function and tuple types can be optional, and `Date`, `Instant` and enums without data have an order.

The [complete list](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/CHANGELOG.md) has the other changes and corrections.

## 0.8.1 {#v0-8-1}

**Replace 0.8.0 with this version.** The language and the libraries are the same. The installers of 0.8.0 lacked files, so programs with `vela.core.http`, `vela.core.graphql` or `vela.core.grpc` failed to build. The Windows installers also lacked a project that desktop programs and `vela.core.app` need. A release is now published only after the archive and the MSI, PKG or DEB of each platform build a program with every core module.

## 0.8.0 {#v0-8-0}

**Update if you use packages of other people.** A dependency could replace a module of the compiler by using its name, such as `vela.core.crypto`. The compiler now always uses its own module.

Types and constants belong to their module. [Two modules can declare the same name](../overview/modulos#type-namespaces), and `alias.Type` chooses one. An ambiguous name reports `VEL3050`.

The compiler [reuses the generated code of unchanged functions](../overview/development#body-cache) between commands in large packages.

On Linux and macOS the build cache moved from `/tmp/vela` to `~/.vela/build`, which other accounts cannot write to. Delete the old folder after upgrading. In a container without a writable home, set `VELA_BUILD_DIR`.

[GraphQL](../guides/graphql) now builds a typed schema from records and enums, with batches, subscriptions and limits. The endpoint accepts `POST` only as `application/json`, and hides the message of an exception from the client.

[gRPC](../guides/grpc) now uses typed messages from records and enums, with streams in both directions, a client, authentication, TLS and a health check. Vela prints the `.proto` contract for other languages. An exception in a `grpc.map` handler reaches the client without its message. Large messages wait one at a time in a stream, and the server [closes the connections of clients that disappear](../guides/grpc#security).

In REST, `request.path` now has the spelling of the registered route. Until now a [filter](../examples/http-pipeline) that compared it with `/admin` missed `/ADMIN` and `/admin/`, and the route answered. Update servers that protect routes this way.

`record with { field: value }` [copies a record](../language/tour#copy-a-record) with other values. A variant with data is a function that you can pass by name, and [lists](../language/collections#list) have `copy`, `insert` and `remove_at`.

The name of a function is a typed value. Functions can return tuples, and a class parameter can have a name that C# reserves.

[`vela.core.app`](../guides/apps) builds one application for the web, Android and the desktop. The website can be installed and works offline, Android uses native controls, and tests run without a screen. `vela new app` now creates this kind of project. The [portable application](../overview/platforms#portable-app) of 0.7.0 still builds.

[Protect each route of an API](../guides/protect-api) with `@policy` and `@anonymous`, besides `@role`. `http.use_jwt_keys` replaces the signing keys without a restart, `http.issue_token` gives tokens, and `req.cancellation` stops the work of a client that left.

Android test builds keep their signing key, so a new build updates the installed application.

`yaml.deserialize_all<T>` reads [YAML texts with several documents](../examples/data-formats#yaml-documents). The reader accepts aliases, the merge key `<<` and the standard tags, with a limit for what aliases can add. Some texts that are not YAML ended the program, and they now return nothing.

Portable libraries for C and C++ [exchange records with callbacks](../examples/native-targets#callback-records), and several threads can call one binding.

Desktop programs build when the build cache is behind a link, such as `/tmp` on macOS. `vela run` and `vela build` no longer wait for 15 minutes when `dotnet test` starts them.

A type can be called `Task` or `Action`, and a name declared in a block can be declared again after it. When a publish fails, the CLI shows the error of the .NET SDK. `NO_COLOR` and `--color never` also work on a build server such as GitHub Actions.

The [grammar](../language/grammar) is now complete, and tests compare it with the compiler. An [expression can continue on the next line](../language/grammar#lines) without parentheses, and a call accepts any type argument, such as `Vector<(Int, Text)>()`. An empty list of generic parameters, `<>`, is now an error.

One syntax error gives one message, at the place where something is missing. A program with more than 500 nested levels reports `P019`. It previously stopped the compiler.

The [memory model](../language/specification#memory) defines how tasks can share data. The [concurrency guide](../guides/concurrency#share-data) has a complete example.

Lists are faster. An empty one takes 32 bytes instead of 56.

### Package registry {#package-registry}

- `vela-registry` is now a complete gallery server, with accounts, two-factor authentication, API keys with scopes and expiry, owners, reserved prefixes, search, downloads, and unlisted and deprecated versions. It signs the TUF targets in the same transaction that publishes and renews them before they expire. The root key stays offline.
- `vela-registry export-static` writes a signed read-only feed for static hosts. There is also a container image without privileges and with a read-only file system.
- `vela package trust` pins a registry by the fingerprint of its root, `vela package source` sets your default registry, and `vela package restore` restores a whole project at the versions in `vela.lock`.
- `add` and `restore` include the dependencies of packages, select one version of each and explain conflicts. When `add` or `update` fail, `vela.toml` does not change.
- `pack` includes the readme, the icon and the gallery data, and checks the archive with the rules of the registry.
- `vela.lock` records the SHA-256 of each registry archive, and restores and builds refuse another one for a locked version. Older locks stay valid. `vela package restore --locked` fails instead of changing the lock, which is what you want [in CI](/guides/publish-packages#ci).
- The server has [limits for each account](/registry-security#quotas) and for the whole registry, and commands to [remove a malicious package](/registry-security#removal) or close an account. Publishing in a large registry no longer delays other writes.
- Changing or resetting a password deletes the API keys of the account. Wrong passwords count per account and network. Removing an owner withdraws the invitations that they sent. One account cannot hold every upload place, and archives with an ambiguous ZIP directory are refused.

When you upgrade, note that there is no default registry any more. Use `--source`, `VELA_REGISTRY_SOURCE` or `vela package source`. The server has a new configuration and new routes, and `vela-registry import` publishes existing archives. Published names are lower case. Needing two incompatible versions of a package is now an error.

Read [Publish and consume packages](/guides/publish-packages) and [Run your own registry](/guides/run-registry).

## 0.7.0

Use `vela new app` for desktop, WebAssembly and Android applications. The experimental `kernel` and `realtime` templates create Multiboot guests and bounded controllers. Review [target requirements and limits](../overview/platforms).

The [release guide](../overview/next) covers typed YAML, database contracts, resource loans, ABI compatibility and Native AOT. An explicit AOT request requires a native build. This release repairs incomplete run caches and updates YamlDotNet to 18.1.2.

## 0.6.0

[Run the examples](../overview/release-06) for checked SQL, atomic migration batches, asynchronous streams, profiling, NuGet locks and the LLVM, C/C++, WebAssembly and WASI targets. The [Tasks API](../overview/tareas) demonstrates HTTP, dependency injection, SQLite and Swagger. Check the [migration and deployment limits](../overview/evolucion) before upgrading.

## 0.5.0

- `OrderedMap`, `MultiMap`, `LruCache`, `Trie`, and `UnionFind`
- Swagger/OpenAPI in `vela.core.http`, enabled by default in the API template
- Microsoft DI-style `vela.core.di` with constructor injection, lifetimes, scopes, keyed services, validation, and disposal
- GUI layout panels, group boxes, tabs, TreeView, dialogs, clipboard, timers, dispatch, and styling
- `vela vet` linting, an interactive `vela repl`, and `vela test` discovery of
  standalone `*_test.vela` programs in unpackaged directories
- Expanded guides and runnable examples for every new surface

## 0.4.0

- Explicit registry trust, signed root rotation, rollback protection and cache
  reverification; unsigned development restores require `--allow-unsigned`.
- Authenticated, bounded, immutable package publication over HTTPS.
- Corrections for array null safety, optional/struct/result equality, catch
  bindings, JSON conversions, closed databases and handle lifecycle.
- LSP input validation and bounded frames; GraphQL string and JSON correctness.
- HTTP package ranges now match file registry resolution.

## 0.3.1

- ABI v2 ownership, task handles, Text/Decimal imports and C11 headers.
- SQLite/PostgreSQL adapters, capturing callbacks, package restore and gallery
  publication, and language-server foundations.

## 0.3.0

- Avalonia GUI expansion (layouts, menus, rich controls, typed callbacks)
- REST (`vela.core.http`), GraphQL (`vela.core.graphql`), gRPC (`vela.core.grpc`)
- Adapter staging for HTTP/gRPC runtimes
- Mintlify documentation site

## 0.2.0

- Desktop GUI foundation

## 0.1.0

- Initial public compiler release

See the root [`CHANGELOG.md`](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/CHANGELOG.md) for the full list.
