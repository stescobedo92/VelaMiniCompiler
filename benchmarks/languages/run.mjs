// Builds the same nineteen tests in Vela, C++, Rust, Go and C#, runs them by turns and prints their times. Each test has
// a process of its own, so that the memory that another one used does not change its time.
//
//   node benchmarks/languages/run.mjs [--rounds 3] [--only vela,rust] [--tests fib,trees] [--memory yes] [--cores 5555]
//                                     [--vela "dotnet vela.dll"] [--json results.json]
//
// A language whose compiler is not installed is left out. The command fails if two languages give different results.
import { spawnSync } from "node:child_process";
import { existsSync, mkdirSync, readdirSync, writeFileSync } from "node:fs";
import { cpus, platform, arch } from "node:os";
import { join, resolve } from "node:path";
import { exe, here, isWindows, onCores, output, printTable, readOptions, run } from "./tools.mjs";
import { summarize, improvement, overallImprovement } from "./statistics.mjs";

const options = readOptions({ rounds: "3", only: "", tests: "", memory: "", cores: "", vela: process.env.VELA ?? "vela", json: "", baseline: "", regression: "" });
const rounds = Number(options.rounds);
const threshold = Number(options.regression);
if (!Number.isSafeInteger(rounds) || rounds < 1 || (options.regression && (!options.baseline || !Number.isFinite(threshold) || threshold < 0))) {
  throw new Error("Supply a positive integer --rounds and use --regression <percent> with --baseline <executable>.");
}
const works = (command, args) => run(command, args).status === 0;

/** Finds clang++ or g++. The clang++ of Visual Studio also needs the script that says where the headers are. */
function findCpp() {
  const candidates = [process.env.CXX, "clang++"].filter(Boolean).map((command) => ({ command }));
  if (isWindows) {
    const root = join(process.env.ProgramFiles ?? "C:\\Program Files", "Microsoft Visual Studio");
    for (const version of existsSync(root) ? readdirSync(root) : []) {
      for (const edition of readdirSync(join(root, version))) {
        const tools = join(root, version, edition, "VC");
        candidates.push({
          command: join(tools, "Tools", "Llvm", "x64", "bin", "clang++.exe"),
          setup: join(tools, "Auxiliary", "Build", "vcvars64.bat"),
        });
      }
    }
  }
  candidates.push({ command: "g++" });
  return candidates.find((candidate) => works(candidate.command, ["--version"]));
}

function buildCpp() {
  // Without the alignment, `shapes` takes 20 or 51 ms. It depends on the other functions of the program.
  const args = ["-std=c++20", "-O2", "-falign-functions=64", "main.cpp", "-o", target("cpp")];
  const folder = join(here, "cpp");
  if (!cpp.setup) {
    return run(cpp.command, args, folder);
  }
  const script = join(output, "cpp", "build.cmd");
  writeFileSync(script, `@call "${cpp.setup}" >nul\r\n@"${cpp.command}" ${args.map((arg) => `"${arg}"`).join(" ")}\r\n`);
  return run("cmd", ["/d", "/c", script], folder);
}

const [velaCommand, ...velaArguments] = options.vela.split(" ");
const cpp = findCpp();
const rid = `${isWindows ? "win" : platform() === "darwin" ? "osx" : "linux"}-${arch() === "arm64" ? "arm64" : "x64"}`;
const target = (name) => join(output, name, name + exe);
const languages = [
  {
    name: "vela",
    title: "Vela",
    version: () => run(velaCommand, [...velaArguments, "--version"]),
    build: () => run(velaCommand, [...velaArguments, "build", join(here, "vela"), "--output", join(output, "vela")]),
    program: () => join(output, "vela", "main" + exe),
  },
  {
    name: "cpp",
    title: "C++",
    version: () => (cpp ? run(cpp.command, ["--version"]) : { status: 1 }),
    build: buildCpp,
  },
  {
    name: "rust",
    title: "Rust",
    version: () => run("rustc", ["--version"]),
    build: () => run("rustc", ["--edition", "2024", "-O", "main.rs", "-o", target("rust")], join(here, "rust")),
  },
  {
    name: "go",
    title: "Go",
    version: () => run("go", ["version"]),
    build: () => run("go", ["build", "-o", target("go"), "."], join(here, "go")),
  },
  {
    name: "csharp",
    title: "C#",
    version: () => run("dotnet", ["--version"]),
    build: () => run("dotnet", ["publish", "csharp.csproj", "-c", "Release", "-r", rid, "-o", join(output, "csharp"), "--nologo", "-v", "q"], join(here, "csharp")),
  },
];

const measure = (program, test) => run(...onCores(options.cores, program, [test]));

/** Returns the largest number of bytes that each program had in memory while it ran a test. */
function peakMemory(runs) {
  if (!isWindows) {
    const [flag, unit] = platform() === "darwin" ? ["-l", 1] : ["-v", 1024];
    return runs.map(([program, test]) => {
      const text = spawnSync("/usr/bin/time", [flag, program, test], { encoding: "utf8" }).stderr ?? "";
      return Number(/Maximum resident set size \(kbytes\): (\d+)/.exec(text)?.[1] ?? /(\d+)\s+maximum resident set size/.exec(text)?.[1]) * unit;
    });
  }
  const script = `
    Add-Type -Namespace Peak -Name Memory -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct Counters { public uint Size, Faults; public UIntPtr Peak, Now, A, B, C, D, Pages, PeakPages; }
[DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")] public static extern bool Get(IntPtr process, out Counters counters, uint size);
'@
    foreach ($line in [Console]::In.ReadToEnd().Trim().Split([char]10)) {
      $program, $test = $line.Trim().Split([char]9)
      $start = New-Object Diagnostics.ProcessStartInfo $program, $test
      $start.UseShellExecute = $false
      $start.RedirectStandardOutput = $true
      $process = [Diagnostics.Process]::Start($start)
      $handle = $process.Handle
      [void]$process.StandardOutput.ReadToEnd()
      $process.WaitForExit()
      $counters = New-Object Peak.Memory+Counters
      [void][Peak.Memory]::Get($handle, [ref]$counters, [Runtime.InteropServices.Marshal]::SizeOf($counters))
      [Console]::Out.WriteLine($counters.Peak.ToUInt64())
    }`;
  const outcome = spawnSync("powershell", ["-NoProfile", "-NonInteractive", "-Command", script], {
    input: runs.map((item) => item.join("\t")).join("\n"), encoding: "utf8", windowsHide: true,
  });
  return outcome.stdout.trim().split(/\r?\n/).map(Number);
}

const chosen = options.only.split(",").filter(Boolean);
if (options.baseline) {
  // Check before the build: its output may still contain the user's previous executable.
  const baseline = resolve(options.baseline);
  const destination = languages[0].program();
  if (!existsSync(baseline) || (isWindows ? baseline.toLowerCase() === destination.toLowerCase() : baseline === destination)) {
    throw new Error("Save the baseline executable outside the Vela benchmark build directory before comparing.");
  }
}
const ready = [];
for (const language of languages.filter((candidate) => chosen.length === 0 || chosen.includes(candidate.name))) {
  const version = language.version();
  if (version.status !== 0) {
    console.error(`${language.title}: its compiler is not installed, so it is left out.`);
    continue;
  }
  mkdirSync(join(output, language.name), { recursive: true });
  const build = language.build();
  if (build.status !== 0) {
    console.error(`${language.title}: the program does not compile.\n${build.stdout ?? ""}${build.stderr ?? build.error}`);
    process.exit(1);
  }
  language.program ??= () => target(language.name);
  ready.push({ ...language, version: version.stdout.trim().split(/\r?\n/)[0], times: {}, results: {}, memory: {}, samples: {}, summary: {} });
}
if (!ready.length) {
  throw new Error("No selected compiler could build the benchmark.");
}
if (options.baseline) {
  if (!existsSync(options.baseline) || !ready.some(language => language.name === "vela")) {
    throw new Error("--baseline requires a Vela executable and a working Vela compiler.");
  }
  const program = resolve(options.baseline);
  ready.unshift({ name: "baseline", title: "Before", version: program, program: () => program, times: {}, results: {}, memory: {}, samples: {}, summary: {} });
}

const wanted = options.tests.split(",").filter(Boolean);
const tests = [
  "fib", "sieve", "matrix", "nbody", "map", "trees", "fannkuch", "spectral", "mandelbrot",
  "queens", "quicksort", "levenshtein", "crc", "shapes", "graph", "words", "closures", "sort", "text",
].filter((test) => wanted.length === 0 || wanted.includes(test));
if (!tests.length || wanted.some(test => !tests.includes(test))) {
  throw new Error("Unknown benchmark selection.");
}
for (let round = 0; round < rounds; round++) {
  const order = round % 2 ? [...ready].reverse() : ready;
  for (const test of tests) {
    for (const language of order) {
      const outcome = measure(language.program(), test);
      const line = outcome.stdout?.match(/^(\w+) (\d+(?:\.\d+)?) (-?\d+)\s*$/);
      if (outcome.status !== 0 || line?.[1] !== test) {
        console.error(`${language.title}: the test '${test}' ended with code ${outcome.status}.\n${outcome.stdout}${outcome.stderr}`);
        process.exit(1);
      }
      language.times[test] = Math.min(language.times[test] ?? Infinity, Number(line[2]));
      (language.samples[test] ??= []).push(Number(line[2]));
      if (language.results[test] !== undefined && language.results[test] !== line[3]) {
        throw new Error(`Inconsistent result from ${language.title} on ${test}.`);
      }
      language.results[test] = line[3];
    }
  }
}

const rows = [["Test", ...ready.map((language) => language.title)], ["---", ...ready.map(() => "---:")]];
let differs = false;
for (const test of tests) {
  for (const language of ready) {
    language.summary[test] = summarize(language.samples[test]);
  }
  const best = Math.min(...ready.map((language) => language.times[test]));
  rows.push([test, ...ready.map((language) => (language.times[test] === best ? `**${language.times[test].toFixed(1)}**` : language.times[test].toFixed(1)))]);
  const results = new Set(ready.map((language) => language.results[test]));
  if (results.size !== 1) {
    differs = true;
    console.error(`${test}: the languages give different results: ${ready.map((language) => `${language.title} ${language.results[test]}`).join(", ")}.`);
  }
}

console.log(`${cpus()[0].model.trim()}, ${platform()} ${arch()}. Milliseconds, least of ${options.rounds} rounds.`);
for (const language of ready) {
  console.log(`- ${language.title}: ${language.version}`);
}
console.log();
printTable(rows);
let timeSavedPercent;
if (options.baseline) {
  const baseline = ready[0];
  const current = ready.find(language => language.name === "vela");
  timeSavedPercent = differs ? null : overallImprovement(tests, baseline.summary, current.summary);
  const comparison = [["Test", "Before median", "Vela median", "Vela p95", "Time saved"], ["---", "---:", "---:", "---:", "---:"]];
  for (const test of tests) {
    const before = baseline.summary[test];
    const after = current.summary[test];
    const gain = improvement(before.median, after.median);
    comparison.push([test, before.median.toFixed(2), after.median.toFixed(2), after.p95.toFixed(2), gain === null ? "n/a" : `${gain.toFixed(1)}%`]);
    if (options.regression && (gain === null || gain < -threshold)) {
      console.error(`${test}: cannot verify the ${threshold}% regression limit.`);
      differs = true;
    }
  }
  console.log("\nMilliseconds across rounds (each process reports its fastest of five iterations).\n");
  printTable(comparison);
  console.log(`Time saved (geometric mean of median time ratios): ${timeSavedPercent === null ? "n/a" : `${timeSavedPercent.toFixed(2)}%`}.`);
}
if (options.memory) {
  const runs = tests.flatMap(test => ready.map(language => [language.program(), test]));
  const peaks = peakMemory(runs);
  if (peaks.length !== runs.length || peaks.some(value => !Number.isFinite(value) || value <= 0)) {
    throw new Error("Could not measure peak memory for every program.");
  }
  ready.forEach((language, index) => tests.forEach((test, place) => (language.memory[test] = peaks[place * ready.length + index])));
  console.log("\nMegabytes of memory, the most that each program had.\n");
  printTable([rows[0], rows[1], ...tests.map((test) => [test, ...ready.map((language) => (language.memory[test] / 1e6).toFixed(0))])]);
}
if (options.json) {
  writeFileSync(options.json, JSON.stringify({
    processor: cpus()[0].model.trim(),
    system: `${platform()} ${arch()}`,
    rounds, cores: options.cores, timeSavedPercent,
    languages: ready.map(({ name, title, version, times, results, memory, samples, summary }) => ({ name, title, version, times, results, memory, samples, summary })),
  }, null, 2) + "\n");
}

process.exit(differs ? 1 : 0);
