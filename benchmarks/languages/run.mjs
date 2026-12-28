// Builds the same tests in Vela, C++, Rust, Go and C#, runs them by turns and prints their times. Each test has a process
// of its own, so that the memory that another one used does not change its time.
//
//   node benchmarks/languages/run.mjs [--suite standard|general] [--rounds 3] [--warmup 1] [--only vela,rust] [--tests fib,trees] [--memory yes] [--cores 5555] [--profile standard|tuned] [--seed 1] [--bootstrap 2000]
//                                     [--vela "dotnet vela.dll"] [--json results.json]
// Warm-up rounds record nothing, each recorded round shuffles the order with --seed, and the JSON
// report carries every sample, the A/A noise and the section 6.5 verdicts. The tuned profile applies
// the section 6.3 compiler flags without PGO (design/decisions/0003-tuned-profile-without-pgo.md).
//
// A language whose compiler is not installed is left out. The command fails if two languages give different results.
import { spawnSync } from "node:child_process";
import { existsSync, mkdirSync, readdirSync, writeFileSync } from "node:fs";
import { cpus, platform, arch } from "node:os";
import { join } from "node:path";
import { exe, here, isWindows, onCores, output as outputRoot, printTable, readOptions, run, savedProgram } from "./tools.mjs";
import { summarize, improvement, overallImprovement, seededRandom, shuffled, ratioInterval, aaNoise, verdict, geometricMeanRatio } from "./statistics.mjs";

const options = readOptions({ suite: "standard", rounds: "3", warmup: "0", profile: "standard", seed: "1", bootstrap: "2000", only: "", tests: "", memory: "", cores: "", vela: process.env.VELA ?? "vela", json: "", baseline: "", regression: "", "vela-executable": "" });
// Work on the compiler looks at the standard tests. The general ones are kept apart from it, to know whether an improvement
// also reaches programs that nobody had in mind.
const suites = {
  standard: [
    "fib", "sieve", "matrix", "nbody", "map", "trees", "fannkuch", "spectral", "mandelbrot",
    "queens", "quicksort", "levenshtein", "crc", "shapes", "graph", "words", "closures", "sort", "text",
  ],
  general: [
    "json", "dijkstra", "life", "lz", "vm", "bigint", "hash32", "kruskal", "bst", "knapsack", "lu", "logs", "collatz", "rpn",
  ],
};
if (!Object.hasOwn(suites, options.suite)) {
  throw new Error(`Unknown suite '${options.suite}'. Suites: ${Object.keys(suites).join(", ")}.`);
}
const sources = options.suite === "standard" ? here : join(here, options.suite);
const output = options.suite === "standard" ? outputRoot : join(outputRoot, options.suite);
const rounds = Number(options.rounds);
const warmup = Number(options.warmup);
const bootstrap = Number(options.bootstrap);
const seed = Number(options.seed);
const tuned = options.profile === "tuned";
const x64v3 = arch() === "x64" ? "x86-64-v3" : null;
/** One bootstrap stream per language/test cell, so Monte Carlo error is not shared across the table. */
function cellSeed(language, test) {
  let value = seed >>> 0;
  for (const character of `${language}:${test}`) value = (Math.imul(value, 31) + character.charCodeAt(0)) >>> 0;
  return value;
}
const threshold = Number(options.regression);
if (!Number.isSafeInteger(rounds) || rounds < 1 || !Number.isSafeInteger(warmup) || warmup < 0 || !Number.isSafeInteger(seed)
  || !Number.isSafeInteger(bootstrap) || bootstrap < 100 || !["standard", "tuned"].includes(options.profile)
  || (options.regression && (!options.baseline || !Number.isFinite(threshold) || threshold < 0))) {
  throw new Error("Supply --rounds >= 1, --warmup >= 0, --bootstrap >= 100, --profile standard|tuned, and use --regression <percent> with --baseline <executable>.");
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
  const args = tuned
    ? ["-std=c++20", "-O3", "-falign-functions=64", ...(x64v3 ? [`-march=${x64v3}`] : []), "-flto", "-ffp-contract=off", ...(isWindows ? ["-fuse-ld=lld"] : []), "main.cpp", "-o", target("cpp")]
    : ["-std=c++20", "-O2", "-falign-functions=64", "main.cpp", "-o", target("cpp")];
  const folder = join(sources, "cpp");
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
    build: () => run(velaCommand, [...velaArguments, "build", join(sources, "vela"), "--output", join(output, "vela"), ...(tuned && x64v3 ? ["--cpu", x64v3] : [])]),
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
    build: () => run("rustc", tuned
      ? ["--edition", "2024", "-C", "opt-level=3", ...(x64v3 ? ["-C", `target-cpu=${x64v3}`] : []), "-C", "lto=fat", "-C", "codegen-units=1", "main.rs", "-o", target("rust")]
      : ["--edition", "2024", "-O", "main.rs", "-o", target("rust")], join(sources, "rust")),
  },
  {
    name: "go",
    title: "Go",
    version: () => run("go", ["version"]),
    build: () => run("go", ["build", "-o", target("go"), "."], join(sources, "go"), tuned && x64v3 ? { GOAMD64: "v3" } : {}),
  },
  {
    name: "csharp",
    title: "C#",
    version: () => run("dotnet", ["--version"]),
    build: () => run("dotnet", ["publish", "csharp.csproj", "-c", "Release", "-r", rid, "-o", join(output, "csharp"), "--nologo", "-v", "q", ...(tuned && x64v3 ? [`-p:IlcInstructionSet=${x64v3}`] : [])], join(sources, "csharp")),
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
const binary = options["vela-executable"] && savedProgram(options["vela-executable"], options.json);
const baselinePath = options.baseline && savedProgram(options.baseline, options.json, binary ? null : languages[0].program());
const ready = [];
for (const language of languages.filter((candidate) => chosen.length === 0 || chosen.includes(candidate.name))) {
  if (binary && language.name === "vela") {
    ready.push({ ...language, program: () => binary, version: binary, times: {}, results: {}, memory: {}, samples: {}, summary: {}, aa: {} });
    continue;
  }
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
  ready.push({ ...language, version: version.stdout.trim().split(/\r?\n/)[0], times: {}, results: {}, memory: {}, samples: {}, summary: {}, aa: {} });
}
if (!ready.length) {
  throw new Error("No selected compiler could build the benchmark.");
}
if (baselinePath) {
  if (!ready.some(language => language.name === "vela")) {
    throw new Error("--baseline requires a Vela candidate.");
  }
  ready.unshift({ name: "baseline", title: "Before", version: baselinePath, program: () => baselinePath, times: {}, results: {}, memory: {}, samples: {}, summary: {}, aa: {} });
}

const wanted = options.tests.split(",").filter(Boolean);
const tests = suites[options.suite].filter((test) => wanted.length === 0 || wanted.includes(test));
if (!tests.length || wanted.some(test => !tests.includes(test))) {
  throw new Error("Unknown benchmark selection.");
}
for (let round = -warmup; round < rounds; round++) {
  const order = shuffled(ready, seededRandom(seed + round));
  for (const test of tests) {
    for (const language of order) {
      const outcome = measure(language.program(), test);
      const line = outcome.stdout?.match(/^(\w+) (\d+(?:\.\d+)?) (-?\d+)\s*$/);
      if (outcome.status !== 0 || line?.[1] !== test) {
        console.error(`${language.title}: the test '${test}' ended with code ${outcome.status}.\n${outcome.stdout}${outcome.stderr}`);
        process.exit(1);
      }
      if (round >= 0) language.times[test] = Math.min(language.times[test] ?? Infinity, Number(line[2]));
      if (round >= 0) (language.samples[test] ??= []).push(Number(line[2]));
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
    language.aa[test] = aaNoise(language.samples[test], { iterations: bootstrap, seed: cellSeed(language.name, test) });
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
const velaLanguage = ready.find(language => language.name === "vela");
const comparisons = [];
if (velaLanguage && !differs) {
  for (const rival of ready.filter(language => language.name !== "vela" && language.name !== "baseline")) {
    const perTest = {};
    for (const test of tests) {
      const interval = ratioInterval(velaLanguage.samples[test], rival.samples[test], { iterations: bootstrap, seed: cellSeed(rival.name, test) });
      const noise = Math.max(velaLanguage.aa[test]?.noise ?? 0, rival.aa[test]?.noise ?? 0);
      perTest[test] = { ...interval, noise, verdict: verdict(interval, noise) };
    }
    comparisons.push({ rival: rival.name, title: rival.title, geometricMeanRatio: geometricMeanRatio(tests, velaLanguage.summary, rival.summary), tests: perTest });
  }
}
if (comparisons.length) {
  const table = [["Test", ...comparisons.map(item => `Vela/${item.title}`)], ["---", ...comparisons.map(() => "---")]];
  for (const test of tests) {
    table.push([test, ...comparisons.map(item => {
      const value = item.tests[test];
      return value.ratio === undefined ? "n/a" : `${value.ratio.toFixed(3)} [${value.low.toFixed(3)}, ${value.high.toFixed(3)}] ${value.verdict}`;
    })]);
  }
  console.log("\nMedian ratios with bootstrap 95% intervals; below 1, Vela is faster. Verdicts follow section 6.5.\n");
  printTable(table);
  for (const item of comparisons) {
    console.log(`Geometric mean Vela/${item.title}: ${item.geometricMeanRatio === null ? "n/a" : item.geometricMeanRatio.toFixed(3)}.`);
  }
}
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
    suite: options.suite, rounds, warmup, profile: options.profile, pgo: false, seed, bootstrap, cores: options.cores, timeSavedPercent, comparisons,
    languages: ready.map(({ name, title, version, times, results, memory, samples, summary, aa }) => ({ name, title, version, times, results, memory, samples, summary, aa })),
  }, null, 2) + "\n");
}

process.exit(differs ? 1 : 0);
