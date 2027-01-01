# Changelog

## Unreleased

### Upgrading

- **Changed, PostgreSQL:** a connection to another computer needs TLS and a valid certificate with the name of the server, unless the connection string has `SSL Mode`. Until 0.14 it was encrypted only if the server offered it, and any certificate was accepted. If your own authority signed the certificate, add `Root Certificate=/path/ca.pem`. If the server has no TLS, write `SSL Mode=Disable`. If you use the encryption of Kerberos, write `GSS Encryption Mode=Require`. Connections to `localhost`, a loopback address or a Unix socket do not change. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/data.html#postgres-tls).
- **Changed, packages:** a project that takes packages from two registries stops when two packages want the same name from each one. Declare that package in `vela.toml` with the `source` that you trust. A published package that uses a local path or names another registry is refused, and so is a registry address with a user name or a password, which Vela never sent.
- **Changed, packages:** `vela check` and `vela vet` no longer create or change `vela.lock`. `vela package restore`, `vela build`, `vela run` and `vela test` do it, as before.
- **Changed, packages:** `vela package restore` does not ask the registry about a package that the cache has with the SHA-256 of `vela.lock`. If the registry replaced that archive, `vela package update` and a computer without the package say so, as before. The packages that 0.14 left in the cache are verified with the registry once more.
- **Changed, packages:** the version range of a dependency has 256 characters at most, and every part of it has to be valid. Until 0.14 an error in a later part was only found with some versions.
- **Changed, packages:** `vela package add NAME`, without a range, writes `^1.2.0` when the newest version is 1.2.0. Until 0.14 it wrote `*`, so `vela package update` could move the project to a version that breaks it. Change the `*` of your `vela.toml` files by hand.
- **Changed, HTTP:** `http.use_jwt` and `http.use_jwt_keys` refuse a public key as a secret when it is a PEM or the Base64 of a SubjectPublicKeyInfo, because anybody could sign tokens with it. They do not detect other forms, such as a JWK.
- **Changed, tools:** `vela` looks for `dotnet`, `clang` and `ld.lld` in the absolute folders of `PATH` and in the places where they are usually installed. `vela-dap` looks for `vela` beside itself and in `PATH`. If you keep one of these programs in another place, write its path in `VELA_CLANG`, `VELA_LLD`, `VELA_PATH` or `velaPath`. See [the security model](https://stescobedo92.github.io/VelaMiniCompiler/reference/security.html#tools).
- **Changed, tools:** the compiler only uses the runtime projects that are installed with it. The standalone executable of a release has none, so `vela build`, `vela run` and `vela doctor` say so and stop, even inside the repository of Vela. Use an installer, a portable archive or the build in `src/Vela.Cli/bin`.
- **Changed, tools:** `vela doc`, `vela portable` and `vela package pack` stop when the path where they write goes through a symbolic link that is inside the working folder. If the link is yours, write the real folder in `--output`.
- **Changed, registry server:** the first start changes the database, and an older version cannot open it afterwards. [Make a backup](https://stescobedo92.github.io/VelaMiniCompiler/guides/run-registry.html#upgrade) first. Sessions older than 30 days end.
- **Changed, output:** when the output goes to a file or to another program and many lines come together, a line waits about a millisecond, or up to 16 on Windows 10 before the version 1803 and on Windows Server 2016 or earlier, so that they share a write. The lines that wait go out before standard error, a question, another process and a native library, and at the end of the program, also after a failure or Ctrl+C. They are lost if the process ends at once: with `kill -9`, with `SIGHUP` when the terminal closes on Linux and macOS, or when a native program runs out of stack. In a terminal nothing changes. A small native program grows about 170 KB on Linux and 110 KB on Windows, because it handles the signals to stop. See [the reference](https://stescobedo92.github.io/VelaMiniCompiler/reference/core-modules.html#output).
- **Changed, NuGet:** a build reads the NuGet settings of your user and of the computer, and the `NuGet.Config` files from your user folder up to the root of the drive. Until 0.14 it also read those of the folders above the compiler and above `VELA_BUILD_DIR`. If one of them has a private feed, add it to the `NuGet.Config` of your user. A build also no longer looks for new versions of the workloads of the SDK or repairs them: use `dotnet workload update` and `dotnet workload repair`. See [the security model](https://stescobedo92.github.io/VelaMiniCompiler/reference/security.html#supply-chain).

### Performance

- `print($"...")` writes the line without creating its text first. When the output goes to a file or to another program, printing many lines with a few values takes 10 to 25% less time, and lines of thousands of characters up to 50% less. A function that calls itself and rarely prints a line of more than four parts takes up to 40% less.
- Printing many lines to a file or to another program takes about 80% less time. On Linux, 500,000 lines take 65 ms instead of 300 to a file, and 65 instead of 400 to another program. On Windows they take 50 instead of 810, and 50 instead of 395.
- Comparing two structs with `==` or `!=` takes 1 to 3 ns when the fields are `Int`, `Long` or `Double`, and 3 to 5 ns with short texts. It took 12 to 130 ns in a native program, and up to 200 ns in one that needs .NET.
- A product of two `Long` takes about 60% less time in a native program for x64 built without `--cpu`. It still fails in the same place when the result does not fit.
- A loop does the work of the short functions and methods of several statements that it calls, as it already did with the ones that only return an expression. A program that moves a thousand particles with a method takes about 17% less time. A function that can call itself does not do it, so it reaches the same depth as before, and neither does `--optimize size`. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/performance-tuning.html).
- A loop that keeps the smaller or the greater of two numbers, such as `if candidate < best[i] { best[i] = candidate; }`, computes several elements at a time. Shortest paths between all the nodes of a graph take between 40% and 80% less time from 24 nodes. It works with `if`, `else`, `math.min` and `math.max` over arrays and lists of numbers, and a failure still comes in the same iteration. A loop that writes in several arrays can take up to 1.8 times as long when its condition repeats every few iterations. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/performance-tuning.html#choices).
- A `match` that names every member of an enum does not test the last one, because no other value exists. A short function that only returns a `match` enters the loops and the closures that call it. The same goes for a function that is used as a value, for one that a profile shows as frequent, and for the public ones of a library. It stays a call when it creates lists or texts with values inside, when it compares texts, when it is generic, or when it receives a large value. That is a `Decimal`, a tuple, or an enum, a struct or a record stored as a value with more than three fields in all, or with one that does not fit in a register. A method also receives the record or the struct that has it. A short function that receives a large value also keeps the test. A recursion that calls the same function as a loop also gets its code, so it can use more stack in each level.
- A product of `Int` or `Long` by a number that the compiler knows, such as `h * 31`, compares the other operand with two limits. Loops that spend their time in products of `Long`, or call short functions that have them, usually take between 10% and 40% less time, and most of the ones with `Int` between nothing and 20% less. A few short functions with products of `Int` take between 1% and 7% more. The compiler also uses the value of a `Long` constant, as it did with `Int`.
- A loop over the rows or the columns of a table in one `Array`, such as `table[row * width + column]`, checks the first and the last index before it starts, and no other. So does one that uses the elements before and after the current one, such as `a[i - 1]`. A short `while` with a counter, such as the one of an insertion sort, and a short `for` with `break` or `return` do it after two iterations, when an index has arithmetic or the loop uses two or more elements and does not change all of them. Most `for` loops take between 5% and 60% less time in our tests with rows of 2 elements or more, and a `while` needs longer rows. All of them still fail in the same place with the same message. The guide lists the functions that do not have this. A loop that runs only once or never can take up to 1.6 times as long, because it also has to find out that it is short. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/performance-tuning.html#tables).
- A loop over `table[row][column]`, where the table is an array of arrays such as `Array<Array<Int>>`, finds each row that does not change once before it starts, and checks the first and the last index of each one. A loop over a column checks the first and the last row. In our tests with rows of 100 elements, most of these loops take between 20% and 75% less time: filling a table between 59% and 75%, choosing the objects for a bag about 60%, and the longest common subsequence and a product of matrices of `Int` between 44% and 55%. A loop that runs only once or twice can take up to 20% longer, or up to twice as long when it compares two rows and stops at the first difference. One that counts the cells that meet a condition, three cells of a row at a time, took 35% longer on one of our computers. One with an `if` that skips a row that does not exist can take up to 1.7 times as long with rows of 3 elements, and 1.2 times with 40. A row that is missing or too short still fails in the same place with the same message, and only if the program uses it. A `List` of rows does not have this. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/performance-tuning.html#rows).
- `$"..."` creates its text without a buffer from the pool of .NET when its values are texts, `Bool` or numbers and it has up to four parts with at most one number, or two numbers with a text between them and at most one before them. A loop that creates `$"{first} {last}"` takes 39% less time, `$"{count}"` 34%, `$"{x},{y}"` 23% and `$"{name}: {count}"` 19%. A function that creates these texts also needs less stack. The text is the same.
- A `TextBuilder` that does not leave its function, or the iteration of the loop that creates it, uses again the memory of the last texts of its thread. A thread keeps up to four builders of up to 4,096 characters each, and erases the characters first. Short texts take from 20% to 45% less time, texts of 200 to 4,000 characters from 10% to 35% less, and texts that go into another one that the program is filling from 10% to 60% less. The program creates a new builder, as before, when something else can have it, such as another variable, a list, a function value or a function that receives it. It also does when it calls `clear`, when the function is `async`, when a `return`, `break` or `continue` inside a `try` comes before the last use, when the result of the function uses the builder more than once or in another way than `to_text()`, and when a function that does not return a `Text` calls itself before the text is finished. Texts beyond the first four in use at the same time gain nothing, and functions that call each other many levels deep with a text in use in each can take about 1 ns more for each text.
- A loop that writes the same value at regular distances in an `Array<Bool>` that does not leave its function changes many elements at a time. The loop can go up or down, and be a `for` with a `step`, a `for` with an index such as `y * width + x`, or a `while`. The `sieve` test takes 36% less time. A loop that leaves the array still fails in the same iteration, with the same elements written. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/performance-tuning.html#bool-arrays).
- A loop over an `Array<Double>` or an `Array<Float>` can use vectors when its index has more than one factor that the compiler does not know, as in `(z * height + y) * width + x`. With rows of 16 to 128 elements it takes from 45% to 90% less time.
- A loop that reads what the iteration before wrote, such as a running sum in the rows of a table, no longer looks for vectors in each row. It takes from 10% to 25% less time with rows of 16 to 40 elements. One that reads other rows of the table that it writes, such as the elimination of a matrix, takes up to 25% less with rows of 12 to 48.
- `PriorityQueue` keeps each value once, so it uses half the memory, and compares `Int` and `Long` without a call. `Deque` and `RingBuffer` find their positions without a division. The order in which values leave is the same.
- Taking and releasing a `Mutex` that is free takes about 75% less time, and tasks that compete for one that is held for a short time lose less time. A `Channel` that has room or a value answers `send_async`, `receive_async` and `next_async` without the state of an async function, so passing numbers through a channel with a buffer takes about a third less.
- `list.remove_at(list.count - 1)`, for a list that is used as a stack, takes the element without calling the function that moves the rest.
- **GraphQL:** an answer with several errors reads the document once to find their lines, instead of once for each error.
- A `HashMap<Int, Int>` with space for 262,144 keys or more recognizes consecutive keys when it has 4,096 of them, and keeps them in that order in its index. With space for 524,288 it also recognizes the ones of a loop with another step, such as `i * 10`. A map that nobody reserves has these spaces from key 131,073 on and from key 262,145 on. With a million keys of a loop, adding them takes about half the time of 0.14, and reading them in order less than a third. Other maps take about the same time, except one that uses a small part of the space that it reserves, has keys with a step and mostly looks for keys that are not there: it can take up to a quarter more. The order of iteration does not change.
- A `for` over a list no longer makes a second copy in memory of a struct or a record of more than 16 bytes. Most loops that give a record of four `Double` to a function take about 15% less time, and those that read up to four fields of a struct with six take from 25% to 35% less. A few loops take more, such as one that reads two fields of a record of 24 bytes: 13% on average.
- `vela package restore` downloads up to eight packages at the same time and does not ask the registry for what the cache has. With 50 packages and a network delay of 50 ms, the first restore takes 0.6 s instead of 3.1 s, and the next one 0.03 s instead of 0.56 s.
- `text.try_parse_double` reads a number with few digits, such as a price, in about 60% less time, also with an exponent, as in `1.5e-7`, or with spaces around it. A text of up to 17 characters that is not a number takes 70% less. Some texts take up to 30% more: the ones with 16 or 17 digits, with an exponent above 22 or below -22, or with a long word. The results are the same.
- `text.format_double` takes about 80% less time when the result has up to 15 digits. `text.from_double`, and a `Double` inside a text, as in `$"{price} each"`, take from 45% to 65% less for numbers below 10^9 with up to six decimals. Numbers with more digits take up to 5% more. The text is the same.
- `Int(x)`, `UInt(x)` and `Long(x)` take from 10% to 60% less time in a loop when `x` is a `Double` or a `Float`. A value that does not fit still fails in the same place. The compiler does the conversion when it knows the number, as in `Int(1.0 / STEP)`, so a division by it is a fast one. When only .NET knew the number, as in `Int(size)` with `var size = 1000.0`, a division by it takes about two to four times as long.
- A sum of whole numbers also computes two at a time when some are negative, and from 16 elements instead of 64. A function that cannot take numbers that a program is likely to have, such as a division, which needs them from zero, or a product of `Long`, which needs them to fit in an `Int`, does it from 32. Adding the rows of a table takes from 15% to 80% less time when they have negative numbers or fewer than 64 elements, and a sum of products or remainders up to 15% less with more. What loses: three kinds of rows, from 1 to 35 nanoseconds each, which are a sum of 16 to 20 elements that needs no overflow test, up to 25%, a row with some numbers that the function cannot take, up to 55%, and an `Int` sum of 16 to 130 elements with negative numbers below -30 million, up to 57%. A plain sum of 64 `Long` numbers that are not negative takes up to 22% more, and a longer one up to 15%.

### Added

- The installers, the portable archives and the `install-local` scripts include the debug adapter `vela-dap`. Until 0.14 it had to be built from the repository. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/debugging.html).
- **HTTP:** `http.use_jwt_public_keys` checks tokens that another program signed with RS256 or ES256. The server only has the public keys, so it cannot create tokens. Each key has one algorithm, which the header of a token cannot change. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/protect-api.html#public-keys).
- **Packages:** when two packages accept different ranges of a third one, Vela chooses the newest version that both accept, and `restore`, `add` and `update` say which package decides it. Until 0.14 that was an error if the first one had selected another version, and the application had to declare it.
- **Packages:** a request to a registry is sent again up to two times after a connection that fails or ends in the middle of the answer, HTTP 429 or HTTP 5xx.
- **Packages:** `vela package restore` works without the network when the cache has what `vela.lock` records, and `--offline` makes sure that it does not use it. Those copies count only while you trust the same root of the registry.

### Fixed

- **An assignment inside another expression stores its own value.** With the optimizer, which is on by default, `(x = n) % 2` stored the remainder in `x`, `(a = f()) && g()` stored the result of `f() && g()`, `a[k] = (b[k = 1] + 0.5) * 2.0` changed the element of the new `k`, and `n > 0 && (x = n) > 0` did not compile. `match x = n { … }` stored the result of the `match`, with the optimizer and without it. An assignment to an element, as in `(list[0] = n) > 0`, one in parentheses that is a whole statement, as in `(map["a"] = n);` or `(x += 1);`, and a condition such as `if ready = true` did not compile either. If a program has an assignment inside another expression, build it again.
- A call in parentheses that is a whole statement and returns nothing, as in `(print(1));`, compiles.
- The compiler no longer crashes on a `while` loop inside a `for` that calls a function with more than one statement, or one that calls itself.
- A function that returns `Text` can end with an assignment such as `part = text.slice(part, 0, 2);`. With the optimizer it did not compile.
- A function value can create a small `Array<Int>`, such as `Array<Int>(4)`. With the optimizer it did not compile.
- With the optimizer, a function value can call a function named `Invoke`, which never ended, or pass one named `IsSmall` or `argument0`, and it can read a `Bool` constant of its function. The default function of a parameter can read several parameters before it, also when a loop calls it. The last three did not compile.
- A parameter, or the variable of a `for`, a `match` or a `catch`, can have the name of a function that the same block calls. The call finds the function, as it already did for a `let`. The default value of a parameter could use a variable of the caller with the name of its function, so compile again a program with such names.
- A type or a function can have the name `System` or that of a member that every type has, such as `Equals` or `ToString`. A script can have a function named `script`. In a type, a method named `Equals` or `ReferenceEquals` that receives two values of type `Any` is the error `VEL3000`, instead of one of C#.
- A field can have the name of a type of the generated code, such as `Task` or `Stack`, also in a call that names its arguments in another order. A class or a struct with one of these names shows it when it is printed and in the messages about services, instead of `__t0__Task`.
- A library can export with `ffi` a function of a file with `module`, or one named `Task` or `Stack`. A parameter of that function can be named `Program` or `result`.
- A field of a struct that is declared without `var` can be an optional `Text` or an optional interface.
- **`match` over two texts that are joined compares the whole text.** `match a + b { case "ab" => 1, default => 2 }` compared only `b` and then joined `a` to the result. The same happened with a constant that joins texts with `+`. `match x > 1.0 { ... }` did not compile without parentheses.
- **Debugger:** a program can be debugged when the default value of a parameter is a function that does not read every parameter before it.
- **Tools:** on Linux, `vela build` without `--target` finds the packages of the computer when .NET comes from the packages of the distribution, such as `dotnet-sdk-10.0` of Ubuntu. It asked for packages of `ubuntu.24.04-x64`, which do not exist.
- **Packages:** version 0.1.1 of `vela.std.cli`, `vela.std.config`, `vela.std.http`, `vela.std.log` and `vela.std.test` states its license, Apache-2.0.
- **Packages:** a download that is too slow, a connection that ends in the middle of an archive, a registry that does not answer and a restore that waits for another one end with an error that says so. They kept the command waiting without a limit, or ended it with an internal error. `vela package push` shows the reason of the registry when it refuses a name, and not the advice for a repeated version.
- **Packages:** the client explains, with the registry or the line of `vela.toml`, an answer or an address that it cannot read: half of a character in the JSON (`\ud800`), an empty body, one that does not decompress, or a null character in a path or a source. They ended the command with an internal error, and so did a character set that .NET does not know, which is now ignored because JSON is always UTF-8. Nothing without a valid signature was accepted.
- In a case of a `match` or a `switch` over an enum, `Enum.Member` and a member without the name of the enum always mean that member. Until 0.14, a variable or a field with the name of the enum could hide it: with a field for each member, the program took another case or stopped, and otherwise the generated C# did not build. In a method, `Enum.Member` no longer reads a field of the object with the name of the enum, which needs `self`. Anywhere else, a variable with the name of the enum hides it only for the fields of its record or object, and for a call such as `Shape.Circle(2)`. The variable of a pattern does the same: `case Some(Light) => Light.Red` returns the field `Red` of the value.
- An enum with data and exactly 256 variants now builds.
- `vela test --watch` no longer fails after a change in a program with two records that contain each other.
- A program with a field or a function called `System` builds when it also has a short function. Until 0.14 the generated C# could fail.
- The name of a source file can contain quotes and the characters that end a line in C#, such as U+2028. A text can also contain U+2028 and U+2029. Until 0.14 they broke the generated C#.
- **Concurrency:** a task that takes a `Mutex` again as soon as it releases it can no longer keep it for seconds while others wait. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/concurrency.html#locks-and-sleep).
- A program did not compile, with error VEL9000, when a sum of real numbers in an element used a collection that does not leave its function, as in `totals[order[i]] += 1.5` with a short `Array<Int>` or a long `Array<Bool>`, or `totals[rows[i].count] += 1.5` with a list of lists. It also happened with a call to a parameter that is a function.
- A sum of 64 or more `Int` numbers did not report the overflow of an operation with `-2147483648L`, as in `total += (x - -2147483648L) & 255`. That number is an `Int`, also with the `L`.
- A loop that uses an element and the one before it, such as `a[i] - a[i - 1]`, reads again the one that a call in the loop changes, and `counts[key] = counts.get_or(key, 0) + next(key)` adds to the number that the map had before the call. Until 0.14 the result could be wrong when the call was to a function value with the name of another function, or to a short function with a default value that changes the array or the map.
- A loop over an `Array<Double>` did not report the overflow of an `Int` in some indexes when the operations after it gave a valid index, as in `values[(j + 1 - 1) - k]` when `j` is the largest `Int`.
- A `for` over a `List<Double>` or a `List<Float>` ends with "The list changed while a loop was reading it" when a loop that computes several elements at a time changes the list. It did not notice that change.
- Two loops that add to the same elements in every iteration, as a product of matrices does, compile when the inner one gives a name to an index that uses the outer one, as in `let at = k * width + j;`, and when it only adds a constant or a variable, as in `row[j] += 2.0`. They failed with an error of the generated C#.
- **Collections:** a `Deque` with 1,073,741,824 places or more can grow, and the content of a larger one can go around the end of its array. Until 0.14 both failed with an index outside the array.
- **Debugger:** `vela-dap` serves several connections to its port at the same time until the program connects, limits the length of their first line and then closes the port.
- **Debugger:** `vela-dap` answers with an error when an argument of a request is not valid, such as a path with a null character. Until 0.14 it ended.
- **Tools:** the messages of `vela` show the control characters of a source, a manifest or a registry as visible characters, such as `␛`, and indent the second and next lines of an error. A Windows console without UTF-8 shows `?` instead of the symbols that its code page writes as control characters, such as `→`. The output of your program does not change.
- **NuGet:** a build does not give the analyzers and the source generators of the packages in `[nuget]` to the compiler of C#.
- **Tools:** the files `Directory.Build.props`, `Directory.Build.targets` and `Directory.Packages.props` of the folders above an installed compiler do not change a build.
- The compiler reports `VEL3055` when the types, the default values, the constant texts or the data contracts of a program need too much code. Until 0.14 it could use all the memory. A type with hundreds of levels inside one another could also end the compiler without a message. The generated C# has a long constant only once.
- The title of an application, the version of a library in its C header and the names of an imported library can have any character.
- A program can use the names `__velaSelfName` and `__velaSelfCall`.
- A parallel loop can share a generic record that contains itself with other type arguments.
- A default value that uses itself, as in `fn next(a: Int = next())`, is the error `VEL3023`. An error or a warning inside a default value appears once, and not again for each call.
- The constants of a program can be in any order, also when thousands of them use the next one.
- When a default value fails, the message has its current line, also in a function that did not change since the last build.
- The time to compile a function grows with the number of its blocks and lambdas that declare the same name, and not with the square of that number: 20,000 blocks took 7.3 seconds and take 1.2.

### Security

Compile your programs again to include the changes in collections, processes, JSON and GraphQL.

- **Packages:** somebody who publishes in one registry cannot take the place of a package that comes from another one. `vela package update` shows every package whose registry changes, and `--locked` fails when `vela.lock` has a version that `vela.toml` does not accept.
- **Packages:** every command checks that the files of a package in the cache are still the ones of its archive, and that the archive is the one in `vela.lock`. Until 0.14 a file that something changed in the cache became part of the program.
- **Packages:** `vela.std.log` 0.1.1 writes a message with control characters, such as a line break, as a JSON text. It cannot add a false line to the log or change the terminal of whoever reads it.
- **Packages:** `vela.std.http` 0.1.1 refuses a line break in the host, the path or the content type of a request, and a space in the path, before it connects.
- **Packages:** `vela package pack` stops when a file or a folder of the package is a link, so a link in a pull request cannot publish a private file of the computer. No command writes `vela.lock` through a link.
- **Packages:** one key written in two ways no longer counts as two signatures, a new root of a registry is kept even when the rest of its metadata fails, and an archive with too many files is refused before its list is read into memory.
- **Collections:** `HashMap`, `HashSet`, `OrderedMap`, `SortedMap`, `MultiMap`, `LruCache` and `UnionFind` compute the hash of numbers, `Date`, `Instant` and `Uuid` with a secret of the process. An operation keeps its expected cost with any of these keys that a client sends. Finding a number takes 2 or 3 ns more in a small set, which is about twice the time, and 6 to 9 ns more among a million random numbers. Adding one usually takes up to 30% more. The largest differences are with a million keys, where finding can take 2.5 times as long with `Double` and 3.5 times with a `Decimal` of more than 19 digits. `HashMap<Int, Int>` has its own table, which keeps its speed: it starts with a short hash and changes to one with a secret when a key does not fit near its place. Looking for a key that is not there, or removing one, can take about 1 ns more, and up to 5 ns in a large map.
- **Collections:** the hash of a tuple, a record, a struct, an enum with data, an optional value or a `Result` also depends on a secret. The value can be behind an interface or `Any`, or be a `Double4`. A tuple of numbers and an optional number take about the same time as before, or less when the numbers are small. Finding a tuple of two `Double` or a record of two numbers takes 2 ns more in a small set, and a record of five fields 3 ns more. Among a million, a record of two numbers takes up to twice as long, and one of five fields about three times. A record with a field of an interface also takes twice as long, about 14 ns more. A generic function that creates a collection with a tuple of its type parameter as the key, or gives such a tuple to another generic function or type, takes 1 to 2 ns more in each call. See [the security model](https://stescobedo92.github.io/VelaMiniCompiler/reference/security.html#runtime-adapters).
- **Processes:** the time limit of `system.exec` includes the output. Until 0.14 a process that the program left in the background could keep the call waiting after the limit. Now the result has `timed_out`, `-1` as its exit code and what was written until then. An output that is cut at `max_output_bytes` has no gaps and ends in a whole character. A server with all its threads busy also keeps the limit, with up to about one second more to end the process. There, a process that ends in time can have `timed_out` when no thread was free to read its output.
- **JSON:** `json.is_valid` returns `false` for a text with half of a character, such as `"\ud800"`, as `json.read` and `json.deserialize` already did. `json.compact`, `json.pretty` and `json.try_get_text` report it as a format error that a program can handle, and the other `json.try_get` functions can report it when a name has it. `json.is_valid` takes about half the time with a short text.
- **GraphQL:** the size of the arguments that the fields of a request read has a limit: 10 times what the request sends, and 1 MiB more. A request over the limit is refused before any field runs. A name that is repeated in an object written as the argument of an untyped field is an error, as in a typed one. The name of a variable with half of a character is an error of the request when the operation declares variables. A name, such as an alias, can have 256 characters. A response can have 1,024 bytes for each item that `gql.limits` allows, which is 102,400,000 bytes by default, and never less than 16 MiB. The size is checked while the response is written, after its fields run. Over the limit, `data` is `null` and the error says so. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/graphql.html#limits).
- **Registry server:** the log has a line for each sign-in, change of an account, key, package or owner, and each refused change, with the account, the key and the address. Of the requests above the limits for each minute, it has ten at most. Every entry of the log has its time in UTC, unless you choose another format. `audit` also lists `create-admin` and `reset-password`. See [the events](https://stescobedo92.github.io/VelaMiniCompiler/registry-security.html#security-log).
- **Registry server:** the answers have a restrictive `Content-Security-Policy` and `Referrer-Policy`, and `Strict-Transport-Security` over HTTPS. If your proxy adds the last one, remove it there.
- **Registry server:** a new package name cannot differ from another one only in its separators, such as `acme-http` and `acme.http`. A reserved prefix also covers the names with other separators. Existing packages do not change.
- **Registry server:** a new password cannot be one of the most used ones. The handle, the email address and the name of the registry do not count towards its length. Current passwords keep working.
- **Registry server:** a session ends 30 days after the sign-in, however much it is used. An account can list its sessions and end one. It can have 50, and one more sign-in ends the oldest. A sign-in also ends the session that the browser already had.
- **Registry server:** new recovery codes have 28 characters instead of 10, because the database has only a fast hash of them. The current ones keep working. To replace them, stop two-factor authentication and start it again.
- **Registry server:** when a request needs the password again, the session gets a new token, so a copy of its cookie stops working.
- **Registry server:** a report about a package replaces the previous one of the same account. The registry keeps 50 reports of an account and 5,000 in total, for 180 days. With 5,000, a new one takes the place of the oldest of the account that has the most. `disable-account` also removes the ones of the account.
- **Registry server:** `renew-trust --new-root-key` replaces the root key. Clients follow the change, because the old key signs the new root. A renewal that stops can be repeated. The server refuses another root with the number of one that it published, because clients reject it. `export-static` does the same when the folder has the previous export. No root can name again a targets key that `--new-targets-key` replaced. See [when to use it](https://stescobedo92.github.io/VelaMiniCompiler/guides/run-registry.html#renew).
- **Registry server:** a sign-in with a code encrypts the secret of two-factor authentication again when its key is not the newest one.
- **Registry server:** the connection between your proxy and the server can use HTTPS. See [how to set it up](https://stescobedo92.github.io/VelaMiniCompiler/guides/run-registry.html#internal-https).
- **Registry server:** starting two-factor authentication needs the password when more than ten minutes passed since the sign-in. Starting or stopping it closes the other sessions.
- **Registry server:** after a change of password or of two-factor authentication, or after `reset-password`, the server refuses the sign-ins and requests that began before with the previous credentials. The session that makes the change gets a new token.
- **Releases:** every installer and archive of a release has a signed record of the workflow and the commit that built it. Until 0.14 only the standalone executables had one. A `.cdx.json` file for each platform lists the installed files, with their SHA-256, and the packages inside the programs. See [how to check a download](https://stescobedo92.github.io/VelaMiniCompiler/release/installers.html#verify).

### Documentation

- [Performance](https://stescobedo92.github.io/VelaMiniCompiler/overview/performance.html#general) compares fourteen more programs with C++, Rust, Go and C#. They were written after the optimizer, and in them Vela is behind C++, Rust and Go, and level with C#. `node benchmarks/languages/run.mjs --suite general` repeats the comparison.
- The [stability policy](https://stescobedo92.github.io/VelaMiniCompiler/reference/stability.html) says what 1.x will keep compatible, how a function is retired, how long each version gets fixes and what 1.0 still needs.

## 0.14.0 — 2026-12-28

[What is new](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-14-0) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-14-0) · [Comparison with other languages](https://stescobedo92.github.io/VelaMiniCompiler/overview/performance.html)

### Upgrading

- **Changed, HTTP:** the client raises `VelaNetworkException` when a redirect would send the body of a request to another scheme, host or port. Until 0.13 it sent the body there. This happens with a 307 or 308 answer, and with a 301 or 302 answer to a method other than `POST`. To accept the new address, call `http.request_send` with `max_redirects` 0, check `Location` against the origins you trust and make a new request. A redirect from `http` to `https` on the same host also drops the headers that are not public, such as `Authorization`. See [the guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/rest.html#client-safety-defaults).

### Performance

- A loop that follows a table with the low byte of a number, as a CRC does, does eight steps at a time when the entries of the table can be mixed. The `crc` test takes 72% less time.
- A sum of whole numbers, or of the results of a function value, computes two at a time while none of its operations can fail. The `closures` test takes 50% less time.
- A list of lists that only one variable can reach contains the elements of the inner lists, and not a reference to each one. The `graph` test takes 29% less time.
- An array or a list of numbers that each iteration of a loop creates, and that nothing else can reach, uses the memory of the iteration before.
- A product of matrices of up to 7 × 7 takes about 18% less time than in 0.13.0, which was slower than 0.12.0 with them.
- Ordinary `HashMap<Int, Int>` uses a compact index and grows geometrically. The compiler can reserve space before a loop, fuse integer transformations with `sum`, pack local flags and turn eligible direct tail calls into jumps.

### Added

- `vela analyze --performance`, allocation budget warnings, call profiles, folded stacks, CPU, allocation and GC counters. `vela bench --compare` and the native benchmark runner can check regression thresholds.
- Frozen maps and sets, shared array slices, inline small lists, matrices, tensors, compressed graphs and columnar tables.
- Cancellable HTTP requests and reads, direct UTF-8 JSON handling, a concurrency limit and an opt-in public GET cache. Chunked reads now finish split UTF-8 characters before returning.
- JSON element and SQLite row callbacks, transactional SQLite batches and bounded reuse of prepared queries.
- Virtual lists, deferred and memoized views, batched actions and a bounded cache of local desktop images.

### Fixed

- A loop that fills an array of `Double` could give wrong numbers when its body used a variable and then declared another one with the same name, such as `let y = a[i] * k; let k = 8;`.
- A loop whose variable had the name of its own bound, such as `for n in 0..n`, could lose the check of an overflow or of a division by zero.

## 0.13.0 — 2026-12-24

[What is new](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-13-0) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-13-0) · [Comparison with other languages](https://stescobedo92.github.io/VelaMiniCompiler/overview/performance.html)

### Performance

- A loop that adds rows of `Double` to the same result does four iterations at once. The `matrix` test takes 38% less time.
- A sum of divisions or square roots computes them two at a time and adds them in the order of the code. The `spectral` test takes 30% less time.
- A loop over `Int` that takes the smallest or largest of several numbers, and uses the result of the iteration before, computes four at a time. The `levenshtein` test takes 56% less time.
- A `while` of `Double` operations inside a `for` advances two iterations of the `for` together. The `mandelbrot` test takes 36% less time.
- When one of these results is infinite, undefined or too large, the program repeats that part one iteration at a time, so the failure and the values in the arrays are the same.

### Fixed

- A loop that changes an array lost the overflow of an `Int` in a `let` that no index used, such as `let _k = i + 2147483600;`, or reported it some iterations late.
- `vela build` rejected a valid program with the error `CS0128` when an element changed with the result of a short function and both used the same computed index, such as `c[i * w + j] *= price(b, i * w + j)`.
- A warning inside a loop, such as the one of an unused variable, made the loop slower.

## 0.12.0 — 2026-12-24

[What is new](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-12-0) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-12-0) · [Comparison with other languages](https://stescobedo92.github.io/VelaMiniCompiler/overview/performance.html)

### Performance

- A loop that changes the `Double` fields of the objects of a list checks the results of 64 iterations at once. If one of them is infinite or undefined, or an index is wrong, the objects get their values back and the iterations are repeated one by one, so the failure is the same. The `nbody` test takes 32% less time.
- A loop that takes the number of a list from another list asks the memory for the next lists before it needs them. The `graph` test takes 39% less time.
- A sum in a loop has no check when its largest possible result fits in the type of the variable. The `closures` test takes 21% less time.

### Fixed

- `vela build` rejected a valid program that assigned a field to itself, such as `p.x = p.x`, with the error `CS1717`.

## 0.11.0 — 2026-12-24

[What is new](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-11-0) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-11-0) · [Compute four numbers at a time](https://stescobedo92.github.io/VelaMiniCompiler/guides/simd.html) · [Performance compared with C++, Rust, Go and C#](https://stescobedo92.github.io/VelaMiniCompiler/overview/performance.html) · [Package gallery](https://stescobedo92.github.io/vela-packages-io/)

### Upgrading

- **Changed, data races:** a record that a task reads from a collection, a tuple, a struct or an optional value while another task writes it without a `Mutex` can have fields of both writes. Until 0.10 it was complete. The specification already forbids such programs. A record in a variable or in a field of a class is still complete.

### Performance

- A record with up to four fields, 32 bytes and two references is a value: a list contains its fields and not a reference to an object. The `sort` test takes 46% less time.
- `text.slice`, `text.trim`, `text.split` and `text.lines` do not create a text when the program only reads the part, compares it, searches in it or converts it to a number. The `text` test takes 53% less time.
- A sum in a `HashMap`, such as `counts[word] = counts.get_or(word, 0) + 1`, searches the key once. The `words` test takes 17% less time.

### `vela.core.simd`

- `Double4` has four numbers and the operators `+`, `-`, `*`, `/`, `==` and `!=`. `Mask4` has the four answers of a comparison.
- `read`, `write`, `get`, `min`, `max`, `abs`, `sqrt`, `floor`, `less`, `less_or_equal`, `equal`, `select`, `any`, `all` and `count` work on them. `sum`, `dot`, `smallest` and `largest` also accept a whole `Array<Double>` or `List<Double>`.
- A number that is infinite or undefined raises a failure when it leaves the four, and no operation hides it.
- On an i9-12900K, a Mandelbrot image takes 15.0 ms instead of 46.2, and 2.2 ms with 8 cores. `benchmarks/simd` has the program.

## 0.10.0 — 2026-12-24

[What is new](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-10-0) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-10-0) · [Use several cores](https://stescobedo92.github.io/VelaMiniCompiler/guides/parallel.html) · [Package gallery](https://stescobedo92.github.io/vela-packages-io/)

### Upgrading

- **Changed, structs:** `items[i].method()` changes the struct in the list or the array. Until 0.9.1 it changed a copy without a warning. A change that only a copy would receive is an error: `VEL3031` for the variable of a `for`, an element of a map or the result of a call, and `VEL3004` for a field that is not `var`.

### Several cores

- `vela.core.parallel` has `for_each`, `map`, `sum`, `reduce`, `sort`, `sort_by`, `sort_with` and `cores`. The results have the order of the items and are the same with any number of cores.
- The compiler rejects a loop whose iterations change something that they share (`VEL3054`). It follows the functions that the loop calls.
- The program checks, before the first iteration, that the objects that the loop changes are different ones. It raises `VelaConcurrencyException` when one of them is twice in a list or has another name.
- A failure is the one of the first iteration that fails, and a `Cancellation` stops the loop.
- On an i9-12900K, `mandelbrot` takes 3.6 ms instead of 45.8, and `sort` of two million `Int` takes 2.5 ms instead of 11.4. `benchmarks/parallel` has the program.

### Corrections

- `items[i].field = value` on a struct, and a class field whose value calls a function of the program, ended the build with a C# error.
- The optimizer also works inside function values.

## 0.9.1 — 2026-12-24

[What is new](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-9-1) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-9-1) · [Performance compared with C++, Rust, Go and C#](https://stescobedo92.github.io/VelaMiniCompiler/overview/performance.html) · [Package gallery](https://stescobedo92.github.io/vela-packages-io/)

Compile your program again to make it faster. The language and the libraries are the ones of 0.9.0.

- `sort_with` finds which numbers, dates or moments the function compares, reads them once and sorts them as whole numbers. The `sort` test takes 38% less time and is now faster than C++, Go and C#. Short lists, a subtraction that could overflow and a `NaN` still use the function.
- `sort_by` uses the same sort for numbers, dates and moments.
- A loop over an array of `Int` or `Long` that reads an element and the one before keeps it for the next iteration. The `levenshtein` test takes 41% less time and is now faster than Go and C#.
- `math.min`, `math.max` and `if x < best { best = x; }` have no jump inside a loop where each iteration has its own result.

See the [notes of 0.9.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.9.0) before you update from 0.8.

## 0.9.0 — 2026-12-23

[What is new](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-9-0) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-9-0) · [Performance compared with C++, Rust, Go and C#](https://stescobedo92.github.io/VelaMiniCompiler/overview/performance.html) · [Package gallery](https://stescobedo92.github.io/vela-packages-io/)

Vela has the **Apache 2.0** licence from this version. Read **Upgrading** before you update a server.

### Upgrading

- **Breaking, HTTP filters:** `http.middleware` runs before every answer. In 0.8 it did not run for routes of `http.get`, `http.post`, `http.put` and `http.delete`, Swagger, WebSockets or paths without a route, so a filter that refused everybody still let `/admin` answer. A filter that asks for a session now also asks for it in `/swagger`. Let that path pass if your documentation is public. Only `/health/live` and `/health/ready` skip the filters.
- **Breaking, failures:** the expected failures of the core modules (a file that does not exist, a refused connection, a wrong argument) are Vela exceptions that `catch` receives. `VelaContractException` is now `VelaAssertionException`. The errors of a database are `VelaDatabaseException` with the same `kind` in SQLite, PostgreSQL and DuckDB. A failure that nobody catches prints one line and ends with exit code 1; `VELA_BACKTRACE=1` shows the rest.
- **Changed, HTTP:** `/health/live` and `/health/ready` answer without a token. TLS 1.0 and 1.1 are refused. Only public headers follow a redirect to another origin. The client does not keep cookies. Answers have `X-Content-Type-Options: nosniff` and no `Server`.
- **Changed, databases:** `matches_table` compares which columns can be null, in both directions. A SQLite connection is not pooled unless the connection string has `Pooling`.
- **Changed, processes:** `system.exec` never looks for a program in the current folder, and refuses dangerous arguments for batch files.
- **Changed, compiler:** native programs prefer speed and are up to 25% larger. `vela build --optimize size` prefers size. A generic type or a member with a repeated name reports `VEL3000`, and a value that needs a type reports `VEL3053`. Redirected output is not cut at 80 columns.

### Performance

- The compiler has an optimizer. It writes short functions in the functions that call them, tests several whole-number operations at once, leaves out the tests that cannot fail, and compiles a function that receives another function once for each function that it receives. Every check of the language stays. In 17 programs that 0.8.1 also compiles, the time is 58% shorter on average, from 11% to 95%.
- Whole numbers, real numbers, dates and moments are sorted by their digits, up to 10 times faster. Records and texts are sorted by their positions.
- The compiler writes the code that reads and writes the JSON of each type. Reading takes about half the time.
- An HTTP server answers 9% to 35% more requests each second than one of 0.8.1.
- `benchmarks/languages` has the same nineteen programs in Vela, C++, Rust, Go and C#, and an HTTP server in four of them. In these tests Vela is as fast as Go and C#, close to C++ and slower than Rust.

### Language

- Methods can be generic. Function and tuple types can be optional. Every expression whose type is a function can be called. `[]` and `nil` take the type of their place. A `match` over a `Bool` with both cases needs no default.
- `Date`, `Instant` and enums without data have an order. Tuples and `K: Equatable` types can be keys of a map.
- `Option` and `Result` have `value_or`, and `Result` has `is_ok`.

### Core library

- **Text:** `split`, `join`, `lines`, `replace`, `repeat`, `index_of`, `pad_left`, `trim_start`, `try_parse_decimal`, `format_decimal`, `text.builder()` and more. **Math:** rounding, exponentials, logarithms and trigonometry. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/text-and-numbers.html).
- **Collections:** lists have `sort`, `sort_by`, `sort_with`, `map`, `filter`, `any`, `all`, `sum`, `slice`, `contains`, `binary_search` and more. Maps have `keys`, `values` and `get_or`, and sets have `union`, `intersect` and `except`.
- **Date and time:** the type `Instant`, IANA time zones also in native Windows programs, and the arithmetic of dates. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/date-and-time.html).
- **JSON:** `json.read<T>` says what is wrong and where, and `json.read_partial<T>` accepts missing fields. Records can have optional fields, enums, maps and themselves. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/json.html).
- **Databases:** an optional field of a record is a column that can be null in SQLite, PostgreSQL and DuckDB. Checked SQL accepts `IS NULL` and `IS NOT NULL`. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/data.html#null).
- **Files and console:** atomic writes, binary files, `io.child` for a path that cannot leave its folder, `console.read_line` and `console.read_password`.
- **Encoding:** `url_encode`, `url_decode`, `html_encode`, Base64 and Base64url.

### Security

- `crypto.hash_password` and `crypto.verify_password` keep passwords with PBKDF2 and 600,000 iterations. `crypto.encrypt` and `crypto.decrypt` use AES-256-GCM. A value of `vela.core.secret` writes `***` in a log. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/secrets-and-encryption.html).
- `http.rate_limit` accepts a path with its own limit and answers with `Retry-After`. `http.trust_proxy` tells the clients behind a proxy apart. `http.use_security_headers` protects browsers. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/protect-api.html#limits).
- The HTTP client could send the cookies of one answer in the request of another user, because the whole program shares it.
- A value with a line break cannot add a header to a request or a line to the log of `vela.std.log`.
- 19 of the 27 weaknesses that a review of the core found are closed. The [production page](https://stescobedo92.github.io/VelaMiniCompiler/overview/produccion.html) lists the open ones.

### Fixed

- Native builds on Windows find the linker of Visual Studio, and `vela doctor` reports a missing one.
- `--mode single-file` works with NuGet packages. `vela run` and `vela build` create a missing NuGet lock file, and `--locked` forbids it.
- `db.close` releases the SQLite file on Windows. The name of a SQLite file in a folder can have an equals sign.
- JSON keeps letters such as `é`, files are written without a byte order mark, and redirected output on Windows is UTF-8.
- `@required` and `@max_length` work on optional fields in JSON, YAML and gRPC.
- The name of a program, class or member can be one that the generated C# uses, such as `Console` or `Option`.
- `time.elapsed_milliseconds` does not overflow in a long run. A function inside an interpolated text builds.

## 0.8.1 — 2026-12-23

[What is new in 0.8](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-8-1) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-8-1) · [Package gallery](https://stescobedo92.github.io/vela-packages-io/)

**Replace 0.8.0 with this version.** It has the same language and libraries, and corrects the installers.

- The installers and archives of 0.8.0 lacked source files of two runtime projects. Every program with `vela.core.http`, `vela.core.graphql` or `vela.core.grpc` failed to build with errors such as `CS0234: 'Graphql' does not exist in the namespace 'Vela.Http'`.
- The Windows installers (`.msi` and `-setup.exe`) of 0.8.0 also lacked `app-runtime`, which programs with `vela.core.app` and `vela.core.gui` need. The `.zip` archive had it.
- A release is published only after the archive and the MSI, PKG or DEB of each platform build and run programs, one of them with every core module.

See the [notes of 0.8.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.8.0) for everything new in this series.

## 0.8.0 — 2026-12-23

[What is new](https://stescobedo92.github.io/VelaMiniCompiler/release/changelog.html#v0-8-0) · [Novedades en español](https://stescobedo92.github.io/VelaMiniCompiler/es/release/changelog.html#v0-8-0) · [Package gallery](https://stescobedo92.github.io/vela-packages-io/)

Use an installer or a portable archive for the compiler, language server and runtime projects. After installing, run `vela --version` and `vela doctor`. Entries marked **Breaking** or **Changed**, and **Upgrading** at the end, explain what an existing project may need.

- **Security, packages:** a dependency can no longer replace a module of the compiler. A package named, for example, `vela.core.crypto` took the place of the module with that name, also when it came through another package.
- `vela run`, `vela build` and `vela test` find every runtime project when the build cache is behind a link, such as `/tmp` or `/var` on macOS. Desktop programs failed there with `MSB3202`.
- `vela run` and `vela build` finish when `dotnet test` starts them. On Linux they could wait for 15 minutes after the program ended.
- Types and constants belong to their module, so two modules can declare the same name. Write `alias.Type`, `alias.CONSTANT` or `alias.Enum.Variant` to choose one. An unqualified name exported by two imports reports `VEL3050`. Go to definition and rename in the language server tell them apart. See the [orders example](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.8.0/examples/packages/orders).
- A type can reuse the name of a built-in type, such as `Date`, inside its own module. It previously failed while building the generated C#.
- The compiler reuses the generated code of functions and methods whose own text and dependencies did not change. Editing a type, a constant or an import no longer discards everything else. Packages with at least 128 K characters of source store this code between commands, and `vela clean` removes it. `vela check` on 10,001 functions went from 729 ms to 255 ms, or 481 ms without a stored cache.
- Generated C# names the source file once per declaration. The same 10,001 functions produce 10.5 million characters instead of 16.9 million.
- **Security:** on Linux and macOS the build cache moved from the shared `/tmp/vela` to `~/.vela/build`, with access for the current user only. Another account on the same computer could previously prepare files that `vela run` or `vela build` would reuse. Windows already used a directory of the user. Generated projects also ignore `Directory.Build.props` and similar files in parent directories. Set `VELA_BUILD_DIR` in a container without a writable home. You can delete `/tmp/vela`.
- **GraphQL:** `vela.core.graphql` builds the schema from Vela records, enums and optional types. Add `gql.query<Args, R>`, `gql.mutation`, `gql.field`, `gql.batch` and `gql.subscription`. Clients can use variables, fragments, aliases, `@include`, `@skip` and introspection. Subscriptions use server-sent events. Problems in a schema report `VEL3051`. See the [books example](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.8.0/examples/packages/books-graphql) and the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/graphql.html).
- **Breaking, GraphQL over HTTP:** the endpoint accepts `POST` only with the type `application/json`. Another type returns 415, and a body that is not JSON returns 400. The message of an exception in a resolver no longer reaches the client, so record it with `gql.on_error`. A schema needs at least one query.
- **gRPC:** `vela.core.grpc` derives Protobuf messages from Vela records and enums. Add methods with `grpc.unary<Req, Res>`, `grpc.server_stream`, `grpc.client_stream` and `grpc.duplex`, and call them with `grpc.connect`, `grpc.call_async`, `grpc.read` and `grpc.open`. `grpc.before` authenticates calls, `grpc.use_tls` encrypts them, `grpc.health` adds the standard health service, and `grpc.proto` prints the contract for other languages. `@number(n)` fixes the number of a field. Problems in a message report `VEL3052`. In a local test the server answered as many calls per second as one that uses the classes of the official C# generator. See the [inventory example](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.8.0/examples/packages/inventory-grpc) and the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/grpc.html).
- **gRPC, changed:** the message of an exception in a `grpc.map` handler no longer reaches the client, so record it with `grpc.on_error`.
- **gRPC, limits:** a stream holds fewer messages when they are large, and the server closes the connection of a client that does not answer for 50 seconds. A header, a trailer or a reply that is not valid ends only its own call. The numeric keys of a map in a message are hashed with a secret, so a client cannot choose keys that make it slow.
- **Core functions:** the arguments of a core function can start with `await`, as in `grpc.start(await create())`. It failed to compile when the value was the first argument.
- **Recursive generic types:** the compiler reports a gRPC message (`VEL3052`) or a GraphQL type (`VEL3051`) that contains itself with a larger type each time. It stopped with a stack overflow.
- **Security, HTTP:** `request.path` has the spelling of the registered route. A filter that compared it with `/admin` previously missed `/ADMIN` and `/admin/`, and the route answered.
- **HTTP:** `@policy(can_read)` runs methods of the controller that decide with the request, and `@anonymous` answers without a token. `http.use_jwt_keys` reads several signing keys again while the server runs, and `http.issue_token` gives tokens with roles and claims. Read them with `http.claim` and `http.has_role`. `req.cancellation` stops when the client leaves. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/protect-api.html) and the [example](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.8.0/examples/packages/invoices-api).
- **HTTP, faster:** a server with JWT reserves about 2.5 KB for each request instead of 22 KB, because it reads the body into shared buffers.
- `channel.next_async(cancellation)` waits for the next value of a channel, and returns nothing when the channel is closed and empty.
- **C and C++:** a callback of a portable library can receive and return records. Several threads can call one binding, a callback can call it again, and a release waits for its turn by returning false. The generated header uses atomic operations of Clang, GCC and MSVC. See the [example](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.8.0/examples/integration/callbacks.vela).
- `record with { field: value }` copies a record and changes the named fields. A variant with data, such as `Event.Moved`, is the function that creates it. Lists have `copy()`, `insert(index, value)` and `remove_at(index)`. See the [example](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.8.0/examples/record-updates.vela).
- The name of a function is a typed value, so `gql.query<Order>(schema, "order", find)` and `let f: Fn<(Int), Int> = double;` compile. A name of another type reports `VEL3002`.
- Fixed programs that passed `vela check` and then failed to build: a function that returns a tuple, a class parameter named like a C# keyword such as `lock`, a public record with a field of a type that is not public, `await` inside an interpolated text, and a type such as `HttpServer` without its `include`, which now reports `VEL3001`.
- **Applications:** `vela.core.app` builds one application for the web, Android and the desktop from a state, actions and a screen written in Vela. It includes storage on the device, requests to servers, an installable website that works offline, native Android controls and tests without a screen. See the [guide](https://stescobedo92.github.io/VelaMiniCompiler/guides/apps.html), the [notes example](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.8.0/examples/apps/notes.vela) and the [tasks example](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.8.0/examples/packages/tasks-app).
- **Changed:** `vela new app` creates a project with `vela.core.app`. The portable application of 0.7.0 still builds, and its example is in `examples/platforms/stock.vela`.
- Android test builds keep their signing key in the build cache, so `adb install -r` updates an installed application. The key was previously discarded after each build.
- A type can have the name of a .NET type that the generated code uses, such as `Task` or `Action`. A name declared in a block can be declared again after it. Both previously failed while building the generated C#.
- **YAML:** `yaml.deserialize_all<T>` reads a text with several documents. The reader accepts aliases, the merge key `<<` and the standard tags, with a limit for what aliases can add. Texts with aliases or tags were previously rejected. See the [example](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.8.0/examples/integration/deployments.vela).
- Some texts that are not YAML, such as `a: {b: - z}`, ended the program. They now return nothing, like the others.
- **Security, applications:** a link on the desktop opens only `https`, `http`, `mailto` and `tel`, the desktop does not read images with too many pixels, and the logs show addresses without users or queries.
- A failed publish shows the error of the .NET SDK. The message was previously empty in some cases.
- `NO_COLOR` and `--color never` also remove the formatting on a build server such as GitHub Actions. Redirected output there is now plain text.
- `VelaCompilation.Intermediate` is null when `VelaCompileOptions.SyntaxCache` is set, unless the compilation also collects the semantic model.
- **Grammar:** the [grammar page](https://stescobedo92.github.io/VelaMiniCompiler/language/grammar.html) lists every token, production and contextual word, and how the parser continues after an error. Tests compare it with the compiler.
- **Line breaks:** an expression can continue on the next line without parentheses, and a call accepts any type argument, such as `Vector<(Int, Text)>()`. A trailing comma is valid in every list between brackets. See the [example](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.8.0/examples/line-breaks.vela).
- **Changed:** an empty list of generic parameters, `<>`, is an error.
- **Errors:** one syntax error gives one message, at the place where something is missing. A missing `}` names the line of its `{`. A message shows at most 160 characters of a long line.
- The compiler stopped with a stack overflow when a program had many nested levels. The limit is now 500, and more levels report `P019`.
- A local function value hides a function with the same name when you call it, as it already did when you read it.
- **Memory model:** the [language contracts](https://stescobedo92.github.io/VelaMiniCompiler/language/specification.html) define which operations order two tasks and what a data race can do. See the [example](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.8.0/examples/shared-state.vela).
- **Lists, faster:** an empty list takes 32 bytes instead of 56, and reading or writing an element takes about 20% less time.

### Package registry

- `vela-registry` is now a complete gallery server: accounts with two-factor authentication, API keys with scopes, patterns and expiry, package owners, reserved prefixes, search, download counts, unlisting and deprecation. It signs the TUF targets in the same transaction that publishes a version and renews them before they expire. The root key stays offline.
- `vela-registry export-static` writes a signed read-only feed for a static host such as GitHub Pages. `src/Vela.Registry.Server/Dockerfile` builds a non-root image that runs with a read-only file system.
- `vela package trust` pins a registry by the fingerprint of its root, and `vela package source` sets your default registry. `vela package restore` in a project restores every dependency at the versions in `vela.lock`.
- `vela package add` and `restore` include the dependencies of packages, select one version of each and explain conflicts. `add` and `update` leave `vela.toml` unchanged when they fail. `restore` and `outdated` honour prereleases and unlisted versions.
- `vela package pack` includes the readme, the icon and gallery metadata, and checks the archive with the rules of the registry.
- `vela.lock` records the SHA-256 of each registry archive. Restores and builds refuse another archive for a locked version, also when the registry signed it. Older locks stay valid and gain the hashes the next time they are written. `vela package restore --locked` fails instead of changing the lock.
- Each account has limits for versions, new packages and bytes per day and for its total size, and the registry has limits for its total size and for the signed list. `vela-registry set-limits` changes those of one account.
- `vela-registry remove-version`, `remove-package` and `disable-account` remove malicious packages. They show what they would do until you add `--yes`, and `audit` lists what was done. A removed version number cannot be published again.
- Publishing signs the list of versions outside the database lock, so it no longer delays other writes when the registry is large.
- `reset-password` and password changes delete the API keys of the account, and creating a key needs the password again ten minutes after signing in. Wrong passwords count per account and network, so somebody who guesses does not lock the owner out. Removing an owner withdraws the invitations that they sent.
- One account or address can no longer hold every upload place, slow uploads are closed, and archives with an ambiguous ZIP directory are refused.
- See [publish and consume packages](https://stescobedo92.github.io/VelaMiniCompiler/guides/publish-packages.html) and [run your own registry](https://stescobedo92.github.io/VelaMiniCompiler/guides/run-registry.html).

**Upgrading**

- There is no default registry. Pass `--source`, set `VELA_REGISTRY_SOURCE` or run `vela package source` once. Earlier versions used `packages.vela.dev`, which does not exist.
- The registry server has a new configuration and new routes below `/v3` and `/api`. `RegistryRoot`, `Registry:ApiKey` and `POST /packages/{name}/{version}` are gone. `vela-registry import` publishes existing `.vpkg` and `.vlpkg` archives.
- Published names are lower case. A dependency graph that needs two incompatible versions of a package is now an error.

## 0.7.0 — 2026-12-22

[Release guide](https://stescobedo92.github.io/VelaMiniCompiler/overview/next.html) · [Guía en español](https://stescobedo92.github.io/VelaMiniCompiler/es/overview/next.html) · [Application and firmware examples](https://stescobedo92.github.io/VelaMiniCompiler/overview/platforms.html)

Use an installer or a portable archive for the compiler, language server and runtime projects. The standalone compiler is only one part of the distribution. After installing, run `vela --version` and `vela doctor`.

### Build the same app for desktop, browser and Android

```sh
vela new app Stock
vela build Stock --target desktop
vela build Stock --target web
vela build Stock --target android
```

- Share integer state, numeric fields and actions across Avalonia, WebAssembly and Android. Web output includes an offline page. Android produces an aligned unsigned APK and a test APK with a temporary signing key.
- Desktop forms initialize Avalonia before creating windows. Native AOT and framework-dependent executables were exercised on Windows x64. The Android test ran on an API 35 x86-64 emulator. The ARM64 library was cross-compiled.
- Web builds require Clang and wasm-ld. Android builds require a JDK, SDK, Build Tools and NDK. See the platform guide for the full prerequisites.

### Compiler, data and deployment

- Inspect shared HIR and MIR, compare native manifests with `vela abi-check` and use nested records and persistent callback bindings from C or C++. Ownership checks cover explicit resource transfers and loans.
- Deserialize typed YAML and compare declared SQL contracts with SQLite, PostgreSQL and DuckDB schemas. PostgreSQL migration tests cover recovery after replica promotion.
- Explicit `--mode native-aot` now builds natively or reports a failure. Review trimming and native dependencies when upgrading. The run cache rebuilds incomplete runtime outputs.
- Updated YamlDotNet to 18.1.2 for [GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h).

### Experimental systems targets

- `vela new kernel Terminal` and `vela build Terminal --target kernel-x86` produce a Multiboot guest with serial, PS/2, VGA text and timer drivers tested in QEMU.
- `vela new realtime Filter` supports `realtime-x86` and `realtime-avr`. The ATmega2560 profile precomputes all 65,536 byte transitions and was tested in simavr. Hardware timing and safety certification remain outside the verified scope.

## 0.6.0 — 2026-12-20

[English walkthrough](https://stescobedo92.github.io/VelaMiniCompiler/overview/release-06) · [Guía en español](https://stescobedo92.github.io/VelaMiniCompiler/es/overview/release-06)

### Projects and tools

- Multi-file packages, workspaces, visibility, cross-file editor navigation and rename. Watch follows external path dependencies and invalidates callers transitively.
- `vela doctor`, `--version`, `test --watch`, `publish`, per-function `profile` and allocation budgets with `bench --check`.
- Source compatibility checks for 76 historical examples. NuGet dependency audit, exact package versions and opt-in SDK graph locks for development and publish targets.

### Services and data

- HTTP controllers, synchronous and asynchronous middleware, JWT roles, CORS, throttling, TLS, WebSockets, nested JSON, OpenAPI contracts and readable live Swagger responses.
- Checked SQL with `@table` records and diagnostic `VEL3047`, typed parameters, multiple rows, joins, ranges, grouping and asynchronous operations for SQLite, PostgreSQL and DuckDB.
- Migration changes and journal updates now commit in one batch. A failed batch rolls back all pending scripts. Keep transaction control outside migration files.
- UUIDs, dates, immutable byte views, hexadecimal conversion, asynchronous streams, SIMD dot products, record methods, XML attributes, nested YAML paths and bounded regular expressions.

### Targets and limits

- Native AOT for the tested HTTP, SQLite and YAML examples. Use the complete archive or installer for runtime projects. GUI, gRPC, PostgreSQL, DuckDB and NuGet applications still use framework-dependent publishing when requesting AOT.
- Experimental independent typed HIR, control-flow MIR and checked LLVM emission for six scalar types and flat record arguments. C17 and C++17 callers, browser WebAssembly and WASI Preview 1 examples. Single-file `build --target wasm32` and `--target wasi` select Clang by default. Explicit .NET runtime identifiers retain the SDK path.
- Stream warnings now follow aliases, conditional closure and direct closing helpers. General lifetime verification and full-language LLVM support remain open.

## 0.5.0 — 2026-12-20

This release merges the 0.4.0 hardening line (kept below for reference) with
the feature work developed since 0.3.1, and publishes the combined tree as
the stable 0.5.0. Registry trust keeps the stricter of both lines: explicit
trusted roots by default, trust on first use only as an opt-in.

### Security
- Self-hosted registry publishing now requires the `Registry:ApiKey`
  configuration (environment `Registry__ApiKey`); without it publishing is
  disabled with 503. Published versions are immutable (409 on re-upload
  unless `Registry:AllowOverwrite` is set), uploads are capped at 32 MiB,
  and the archive must unpack safely with a manifest matching the route.
- Registry credentials are DPAPI-encrypted for the current user on Windows
  (legacy plaintext entries are re-encrypted on the next write), and
  `vela package push` refuses plain HTTP outside loopback so API keys never
  travel in cleartext. TUF trust on first use is never anchored over plain
  HTTP either (opt in with `VELA_ALLOW_INSECURE_TOFU=1`), and hosts can
  observe first-time pinning through `VelaRestoreOptions.OnTrustAnchored`.
- `SQLitePCLRaw.lib.e_sqlite3` is pinned past CVE-2025-6965 (SQLite
  3.50.2+) and `Tmds.DBus.Protocol` past CVE-2026-39959; NuGet audit now
  covers the transitive graph and NU190x findings fail the build. CI runs a
  vulnerable-package gate, CodeQL, Dependabot, and the debug-adapter tests.
- `execute_params`/`query_params` in `vela.core.sqlite` and
  `vela.core.postgres` bind `$1…$n` placeholders from a `List<Text>` instead
  of interpolating values into SQL text.
- The HTTP client follows redirects manually and drops credential headers
  (`Authorization`, cookies, API keys) across origins or scheme downgrades;
  buffered responses are capped at 32 MiB and each streamed read is
  time-bounded. The HTTP server returns a generic `internal_error` instead
  of exception messages, answers 413 for oversized bodies, and new
  `*_with_headers` routes receive request headers so handlers can
  authenticate callers.
- `vela-dap` rejects DAP frames over 16 MiB, and the debug hook channel
  requires a per-session token (`VELA_DEBUG_TOKEN`) with time-bounded
  connect/handshake, so another local process cannot impersonate the
  debuggee. `global.json` rolls forward within the pinned SDK major again.

### Added
- From the 0.4.0 line: `vela vet` static linting (`--deny-warnings`), an
  interactive `vela repl` with multi-line continuation and rollback of chunks
  that stop compiling, `vela test` discovery of standalone `*_test.vela`
  programs in directories without a package manifest, the restore trust flags
  `--trusted-root`/`--allow-unsigned` (valid only for `vela package restore`),
  hover documentation from `///` comments in `vela-lsp`, and strict JSON-RPC
  framing/message validation (malformed UTF-8, unpaired surrogates, and
  duplicate properties are parse errors; notifications carrying an id and
  requests without `"jsonrpc": "2.0"` are rejected).
- Advanced collections and application composition: `OrderedMap`, `MultiMap`,
  `LruCache`, `Trie`, and `UnionFind`; Swagger/OpenAPI in `vela.core.http`
  (`use_swagger`, route descriptions, embedded offline UI, Bearer metadata,
  and Swagger enabled in the API template); Microsoft DI-style
  `vela.core.di` with automatic primary-constructor injection,
  singleton/scoped/transient lifetimes, scopes, keyed and multi-resolution,
  graph/scope/captive/circular validation, and container-owned disposal; and
  a larger Avalonia GUI surface with layout panels, group boxes, tabs,
  TreeView, folder/confirm dialogs, clipboard, timers, UI-thread dispatch,
  focus, bounds, margins, and text styling. New runnable examples and guides
  cover each area from basic to composed workspace scenarios.
- The documentation site moved from Mintlify plus a custom static builder to
  VitePress (the same stack as the swagger-cpp docs): `docs/` now builds with
  `npm run docs:build` and deploys to GitHub Pages through the two-job
  build/deploy workflow, with new guides (testing, debugging, concurrency,
  native interop, targets, security model) and a graded examples section.
- Debug-variable inspection in `vela-dap`: stops now carry a bounded snapshot
  of visible bindings (collections, tuples, records, `Option`/`Result`) for
  `scopes`/`variables`, and `evaluate` resolves literals plus read-only paths
  such as `user.scores[1]` without executing calls or operators.
- Source-library registry management: a `/search` endpoint on the self-hosted
  registry, a matching file/HTTP search client, and
  `vela package search/add/remove/update/outdated`. Registry dependencies use
  `name = { version = "...", source = "..." }` in `vela.toml`, resolve from the
  verified package cache (`VELA_CACHE_DIR` can override it), and lock portably.
- `vela watch [path] [--test]` reruns `check` (or tests) after `.vela` and
  `vela.toml` changes, ignoring generated output and lockfile rewrites.
- `vela new console|api|library|gui|package <name>` scaffolds dependency-free
  starter projects with manifest, source, README, and `.gitignore`.
- Bitwise operators `&`, `|`, `^`, unary `~`, shifts `<<`/`>>`, and the compound
  assignments `&=`, `|=`, `^=`, `<<=`, `>>=` on Int, UInt, and Long (plus
  non-short-circuit `&`/`|`/`^` on Bool), with C-family precedence
  (`|` < `^` < `&` < equality < relational < shift < additive). Shift counts are
  validated by `VelaNumeric` instead of being masked like C#, so an out-of-range
  count is a source-located arithmetic error. This supersedes the old lexer
  diagnostic that suggested `&&`/`||` for a lone `&` or `|`.
- Uniform collection iteration: `HashMap` and `SortedMap` iterate as
  `(key, value)` tuples, `PriorityQueue` iterates a sorted snapshot in pop
  order without draining, and `BitSet` iterates its set bit indexes. The new
  loop form `for (key, value) in map { }` destructures tuple elements.
- Debug adapter `vela-dap` (`--stdio`): statement-level breakpoints and
  stepping over a loopback hook connection (`vela run` compiles debug hooks
  when `VELA_DEBUG_PORT` is set), with stack trace, pause, and output
  forwarding.
- Structured concurrency: typed `Channel<T>` (bounded with a positive
  capacity, unbounded otherwise) with `try_send`/`send_async`/`try_receive`/
  `receive_async`/`close`, plus `vela.concurrent` mutexes, reader/writer
  locks, `sleep_async`, and task groups whose first failure cancels siblings
  while `task_group_join_async` waits for every spawned item.
- Full HTTP client in `vela.core.http`: `request_send`,
  `request_get_detailed`, and `request_post_detailed` return `HttpResponse`
  (`status`, `body`, `headers`, `url`), following redirects up to a
  caller-supplied limit over one pooled handler; `request_stream` with
  `stream_read`/`stream_close` streams bodies as incrementally decoded UTF-8.
  `vela.std.http` gains header-aware `http_get_with_headers` and `http_post`
  while staying on plaintext TCP.
- ABI v3: `Array<T>` and `Option<T>` of one scalar type cross the native
  boundary as bounds-checked `VelaAbiCodec` buffer payloads through the
  status/result-pointer protocol, and manifests pick version 3 only when a
  signature needs it. C headers expose them as `vela_buffer`. Native exports
  now correctly receive those results through pointers (managed `out`
  parameters are not legal on `UnmanagedCallersOnly` methods), matching the C
  headers and managed `LibraryImport` callers.
- Language-server wave 2: signature help, quick fixes for VEL3008/VELW005/
  VELW006 plus a format-document source action, inferred-type inlay hints,
  full semantic tokens, and document formatting.
- `vela doc` generates a Markdown API page per source file (or one combined
  `.md` file) from the validated documentation comments, rendering
  `@param`/`@returns`/`@throws` sections and omitting `@doc(hidden)`.
- `vela test --coverage` reports statement coverage (per file, uncovered
  lines, and `coverage.json`) from an instrumented test build, and
  `vela.std.test` gains deterministic property-based testing
  (`test_forall_int`/`test_forall_text`) with seeded replay and shrinking.
- Cross-target publishing: friendly target aliases (`wasm32`, `windows`,
  `linux`, `macos`, ...), a target catalog with per-host Native AOT support
  in `vela targets`, early rejection of cross-OS Native AOT builds with an
  actionable message, and shared-library file names chosen by target RID
  (including `.dylib` on macOS). WebAssembly targets stay opt-in behind the
  experimental workload and `VELA_WASM_EXPERIMENTAL=1`.
- `else if` chains (`if a { } else if b { } else { }`), emitted as a flat C#
  `else if` chain.
- Logical operators `&&`, `||`, and `!` with C-family precedence and
  short-circuit evaluation.
- Remainder operator `%` (truncated, like C#; `x % -1` is always 0 and never
  overflows; division by zero raises `VelaArithmeticException`) and compound
  assignment statements `+=`, `-=`, `*=`, `/=`, `%=` on variables, fields, and
  indexed elements. A target with side effects is evaluated exactly once.
- Numeric literals: hexadecimal `0xFF` and binary `0b1010` integers, `_` digit
  separators (`1_000_000`), exponents (`2.5e-3`), and suffixes `L` (Long), `U`
  (UInt), `f` (Float), `d` (Double), and `m` (Decimal). Out-of-range Int literals
  suggest the `L` suffix.
- Range loops: `for i in 0..n` (end excluded), `for i in 1..=n` (end included),
  and `step` (`for i in 10..=0 step -2`) over Int or Long, lowered to plain
  counted C# loops with no allocation and no overflow at the type's limits.
- Interpolated strings `$"Hello {name}, you are {age}"` with nested holes and
  `{{`/`}}` for literal braces, formatted with the invariant culture through
  .NET's pooled interpolation handler (no boxing; only the result is allocated).
- `const NAME: Type = expression;` at top level (any order, cycles reported) or
  inside blocks. Constants are evaluated at compile time and substituted at every
  use, so they cost nothing at run time and keep folding. Constant Int
  expressions that always overflow or divide by zero now warn (`VELW004`).
- Match expressions (`match x { case A => 1, case B => 2, default => 0 }`) and
  if expressions (`if c { a } else if d { b } else { e }`) that produce values,
  lowered to C# switch and conditional expressions (constant patterns, no
  allocation). Switch/match cases now accept any constant, including `const`s.
- Incremental builds. `vela run` and `vela build` reuse a stable workspace per
  program/output (under the system temp directory's `vela` folder), rewrite only
  changed generated files, and skip the .NET SDK entirely when the generated code,
  project, `global.json`, linked runtime sources, and committed outputs are
  unchanged: a repeated `vela run` drops from ~1.8 s to ~0.25 s, and native
  dependencies are no longer re-published on every application build.
- `vela clean` removes the incremental build cache.
- `vela run` streams program output live and forwards standard input; the program
  runs in the caller's working directory (it previously ran inside a temporary
  directory that was deleted afterwards).
- Ctrl+C cancels `run`, `build`, and `package` cooperatively: SDK and program
  process trees are killed, temporary directories are removed, and the exit code
  is 130.
- Enums with data: `enum Shape { Circle(radius: Double), Rect(width: Double,
  height: Double), Empty }`, constructed with `Shape.Circle(2.0)` and matched with
  `case Circle(r)` / `case Shape.Rect(w, _)` (exhaustive). They lower to readonly
  structs with a one-byte tag and field slots shared by type, so values never
  allocate and have value equality. An enum containing itself by value is `VEL3036`.
- Generic constraints `<T: Comparable>`, `<T: Equatable>`, `<T: Numeric>`, and
  `<T: SomeInterface>`, checked at every call and construction site (`VEL3037`).
  Numeric parameters use checked generic math; `==` works on any type parameter.
  Classes and structs convert to interfaces they implement, and interface methods
  can be called on interface values and constrained type parameters.
- Lambdas take up to 16 parameters of any type and return any type; lambdas that
  capture nothing are cached instead of allocating a delegate per evaluation.
- `vela test [path] [--filter text]` runs the `@test` functions of a program in
  declaration order with per-test timing, failure locations, and a summary; the
  test build is cached separately from `vela run`.
- `vela fmt [path] [--check]` formats Vela sources (4-space indentation, normalized
  spacing, comments and line breaks kept, lines over 100 characters wrapped at
  their outermost comma-separated `(...)`/`[...]` list); `--check` fails in CI
  when a file is not formatted.
- Lints: `VELW005` for locals and constants that are never used (`_name` opts
  out) and `VELW006` for `var` bindings that are never reassigned.
- The language server serves hover, go to definition, references, document
  highlight, completion (members after `.`), rename, and document symbols from a
  semantic model the compiler collects on request; each document version is
  compiled once and shared by diagnostics and requests. Bindings are scoped to
  their block, loop, catch clause, match case, or lambda; `self` resolves to its
  enclosing type; built-in functions (`print`, `some`, `List`, …) have hover and
  completion; outline ranges cover whole declarations.
- `vela-lsp` ships with every installer and portable archive as a Native AOT
  binary next to `vela`, and `eng/install-local.*` installs it too.
- `match` patterns may name enum members without the enum (`case Empty`,
  `case Red`), for plain enums and enums with data.
- `vela package restore` is listed in `vela --help`.

### Performance
- Checked arithmetic (`VelaNumeric`) no longer allocates a closure and delegate per
  operator: overflow is detected with branch checks and non-inlined throw helpers,
  so generated `+ - * /` calls inline. Runtime benchmark: 48 ms / 544 MB → 2 ms /
  0 MB per million iterations; numeric conversions no longer allocate.
- Runtime collections expose value-type enumerators (`VelaVector`, `VelaArray`,
  `VelaHashSet`, `VelaQueue`, `VelaStack`, `VelaSortedSet`, `VelaLinkedList`,
  `RingBuffer`, `VelaDeque`), so generated `for` loops no longer box an enumerator.
- Parser documentation lookup is O(log n) per declaration instead of sorting every
  comment for every statement: a 24k-line file now parses in ~41 ms instead of ~2.6 s.
- The emitter folds Int constant expressions (`60 * 60 * 24`, `-3`) and widens Int
  constants to `Long`/`Double`/`Decimal` literals without runtime conversion calls.
  Expressions that would overflow or divide by zero keep their runtime check.
- `VelaHandleTable` grows geometrically (issuing n handles was O(n²)).
- `assert` builds its message only when the assertion fails (an interpolated
  message was formatted on every check) and reports the failing location.
- The formatter reuses the parser's tokens instead of lexing each file twice.

### Fixed
- Runtime arithmetic errors report the column of the failing operator instead of
  the start of the whole expression.
- `-2147483648` is accepted as an Int literal, and negative constants are valid
  `switch`/`match` case values.
- `Option`/`Result` implement value equality, so `==` and hash-set/map keys work;
  comparing an `Option` with `nil` tests for emptiness.
- Releasing a stale ABI task handle no longer cancels the live task that reused its
  slot; a throwing `Dispose` no longer corrupts `VelaHandleTable`, and table disposal
  disposes every value.
- `vela build --output` removes only stale debug files of the artifacts it
  publishes instead of every `*.pdb`/`*.xml`/`*.dbg` in the output directory.
- Invalid command-line options report `VEL9000` instead of crashing, and a temporary
  directory cleanup failure no longer replaces a program's exit code.
- Parser diagnostics describe tokens as written in source (`Expected '{', found 'if'`).
- Reading a missing `HashMap`/`SortedMap` key raises `VelaKeyNotFoundException`
  (catchable, with source location) instead of .NET's `KeyNotFoundException`, and
  out-of-range `BitSet` indexes raise `VelaIndexOutOfRangeException`.
- `SortedMap` keeps an ordered key tree beside a hash map: `first_key`/`last_key`
  are O(log n) without allocation (`last_key` was O(n)) and reads are O(1).
- TCP receive decodes UTF-8 incrementally per connection, so a character split
  across reads is completed by the next read; send/receive use pooled buffers.
- `vela.lock` manifest hashes ignore line endings and a UTF-8 BOM, and the lock
  is written with LF only when it changes, so checkouts with CRLF no longer churn
  it and read-only checkouts can be checked.
- Unused local or catch bindings no longer fail the generated C# build, and NuGet
  vulnerability warnings no longer turn into build errors.
- `let xs: List<Int>=[1]` parses: a `>=` right after a generic argument list is
  split into `>` and `=`.
- Assigning a class to a variable of an interface type it implements, calling
  methods on interface-typed values, and `==` on unconstrained type parameters no
  longer fail.

### Security
- TUF verification deserializes only the exact `signed` element it verified and
  rejects duplicate members; an appended case-variant `"Signed"` member could
  previously override signed target hashes.
- TUF canonical JSON writes strings as raw UTF-8 (escaping only `"` and `\`, as in
  securesystemslib); non-ASCII characters were truncated to one byte, so distinct
  paths shared a signature. Metadata signed with escaped control characters must be
  re-signed.
- `SemVer.TryParse` never throws (an overflowing version directory aborted restores),
  HTTP registries with a base path no longer resolve requests against the host root,
  and registry credentials are created owner-only (0600) before any key is written.
- TUF roots are anchored per registry source in `~/.vela/trust/`
  (relocatable with `VELA_TRUST_DIR`): through an explicit `--trusted-root`
  (or `VELA_TUF_ROOT`), or — only with the `VELA_TRUST_ON_FIRST_USE=1` opt-in —
  the first verified root a signed registry serves. Anchored sources fail
  closed when TUF metadata is missing or malformed; unsigned restores require
  an explicit `--allow-unsigned` (or `VELA_ALLOW_UNSIGNED=1`) and never
  downgrade a trusted source. Root rotation must be signed by the pinned
  keys, root/targets rollback and expired metadata are rejected, and
  thresholds count distinct keys.
- Cached packages are re-verified unless they were verified against the same
  source, archive downloads are capped at the signed length, and extraction is
  limited to 10,000 entries / 512 MiB.
- Package names and versions are validated before any path or URL use (no `..`,
  trailing dots, or Windows device names); the cache stages and moves atomically,
  and the registry server rejects invalid routes instead of writing outside its root.
- SemVer caret ranges follow npm/Cargo on 0.x (`^0.2.3` is `>=0.2.3 <0.3.0`).
- Signed HTTP registries resolve versions from the verified TUF targets metadata
  instead of the unsigned `index.json`, so a registry cannot steer a restore to an
  older signed version. Root rotation walks every published
  `tuf/<version>.root.json` (TUF 5.3), each step signed by the previous and the
  new root, and the registry server serves those files.
- File registries with TUF metadata also choose the version from the signed
  targets: deleting newer version directories no longer rolls a restore back to
  an older signed version, and unsigned version directories are ignored.

## 0.4.0 — 2026-10-29

### Security
- Registry publication now requires a configured API key and HTTPS, validates
  package identities and bounded archives, and publishes versions atomically
  without overwriting existing content.
- Restore requires an explicitly provisioned trusted TUF root by default.
  `--trusted-root` bootstraps registry trust; `--allow-unsigned` is an explicit
  development opt-out and cannot downgrade an already trusted registry.
- Verify consecutive, dual-signed root rotations, persist rollback state, and
  verify cached package bytes before re-extracting them for reuse.
- Isolate caches by registry source and reject unavailable, partial, malformed,
  or expired signed metadata instead of silently accepting unsigned content.
- Validate LSP frames, JSON-RPC messages, Unicode, and message-size limits.

### Fixed
- Uninitialized reference-bearing array slots now raise catchable Vela errors;
  numeric defaults, optional `None`, and `Any` null values remain supported.
- Optional/null, struct, and result equality now generate valid C#, with single
  operand evaluation; unused catch bindings no longer break generated builds.
- JSON integer lookups safely reject other types, closed database operations
  report Vela errors, and handle cleanup preserves lifecycle invariants.
- Invalid task handles cannot cancel another task occupying the same slot.
- GraphQL arguments preserve quoted commas and escapes, and responses remain
  valid JSON; unsupported documents are rejected before invoking resolvers.
- HTTP package ranges select the highest compatible version, matching file
  registry semantics.
- Formatter idempotence tests cover both LF and CRLF checkouts on every platform.

### Migration
- Existing unsigned registries require `vela package restore ... --allow-unsigned`.
  Obtain trusted root metadata through an authenticated, independent channel
  before restoring signed packages with `--trusted-root`.
- Configure `Registry__ApiKey` for publishing to the minimal registry. Plain HTTP
  publishing requires explicit development configuration; existing versions are
  immutable and return HTTP 409 on duplicate publication.
- The signed registry protocol remains a restricted root/targets design, not a
  full TUF implementation with snapshot/timestamp roles and delegated targets.

## 0.3.1 — 2026-07-19

### Added
- ABI import for `Text`/`Decimal`, C11 ABI headers, and ABI v2 ownership runtime
  (`VelaHandleTable`, `VelaAbiBuffer`, task handles).
- Production ABI v2 export protocol: status codes, `out` buffers, and
  `vela_buffer_release` lifecycle (legacy ABI v1 imports still supported).
- ECDSA P-256 signed SDK capability catalog wired into generated project files.
- Broader capturing lambdas / `Fn` values and function-value invocation.
- SQLite and PostgreSQL adapters (`vela.core.sqlite` / `vela.core.postgres`) with
  migrations; TLS HTTP client helpers (`http.request_get` / `http.request_post`).
- Package restore (`vela package restore`) via `Vela.Packages`, optional TUF
  root/targets verification, advanced SemVer ranges, plus `Vela.Registry.Server`
  MVP, registry dogfood example, and `vela-lsp` language-server foundation.
- `vela package` command group for the Vela gallery publish workflow:
  `pack` creates a reproducible `.vpkg` archive (embedded `vpkg.json` with
  SHA-256 file hashes, SemVer 2.0 validation, `--version` override), `login`
  and `logout` manage per-source API keys in `~/.vela/credentials.json`, and
  `push` uploads to a registry, resolving NuGet-style `v3/index.json` service
  indexes to their `PackagePublish` endpoint.
- Five new built-in collections modeled on the most used containers in C++,
  Go, Java, and Rust: `SortedMap<K, V>` (std::map/TreeMap/BTreeMap),
  `SortedSet<T>` (std::set/TreeSet/BTreeSet), `Deque<T>`
  (std::deque/ArrayDeque/VecDeque), `PriorityQueue<T>` binary min-heap
  (std::priority_queue/BinaryHeap), and `LinkedList<T>` (std::list/LinkedList).
- `SortedSet`, `Deque`, and `LinkedList` are iterable with `for`; sorted sets
  iterate in ascending order. `SortedMap` supports indexed reads and writes.
- Ordering validation: sorted and priority collections require keys/elements
  with a defined ordering (numeric, `Bool`, or `Text` with ordinal comparison),
  reported at compile time as VEL3006.
- `examples/collections-extended.vela` demonstrating the new collections.

### Changed
- `CSharpEmitter` split into focused partial modules (`Ffi`, `CoreModules`,
  `Collections`, `Statements`, `Declarations`) without changing hot-path cost.
- `global.json` rollForward set to `latestFeature` for .NET 10 SDK hosts.

## 0.3.0 — 2026-07-18

### Added
- Cross-platform Avalonia GUI (`vela.core.gui`): layouts, menus, file dialogs,
  lists/grids, typed callbacks, slider/textarea/numeric/radio/separator.
- REST hosting (`vela.core.http`) on Kestrel with GET/POST/PUT/DELETE handlers.
- Minimal GraphQL (`vela.core.graphql`) mounted on HTTP.
- Unary gRPC (`vela.core.grpc`) with method-name dispatch.
- Adapter runtimes: `Vela.Http.Runtime`, `Vela.Grpc.Runtime` (plus existing UI).
- Lambdas returning `Text` and `fn(value: Int) -> Void` for API/UI handlers.
- Mintlify documentation site under `docs/` (local preview via `mint dev`).

### Changed
- Release staging includes `http-runtime/` and `grpc-runtime/` beside `ui-runtime/`.
- CI checks API/GUI examples and adapter test projects.
- GitHub Actions release flow reads `VERSION` and ships docs validation with tags.

## 0.2.0

- Desktop GUI foundation and installer PATH improvements.

## 0.1.0

- Initial public compiler release.
