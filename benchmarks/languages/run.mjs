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
import { join } from "node:path";
import { exe, here, isWindows, onCores, output, printTable, readOptions, run } from "./tools.mjs";

const options = readOptions({ rounds: "3", only: "", tests: "", memory: "", cores: "", vela: process.env.VELA ?? "vela", json: "" });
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
  ready.push({ ...language, version: version.stdout.trim().split(/\r?\n/)[0], times: {}, results: {}, memory: {} });
}

const wanted = options.tests.split(",").filter(Boolean);
const tests = [
  "fib", "sieve", "matrix", "nbody", "map", "trees", "fannkuch", "spectral", "mandelbrot",
  "queens", "quicksort", "levenshtein", "crc", "shapes", "graph", "words", "closures", "sort", "text",
].filter((test) => wanted.length === 0 || wanted.includes(test));
for (let round = 0; round < Number(options.rounds); round++) {
  for (const test of tests) {
    for (const language of ready) {
      const outcome = measure(language.program(), test);
      const line = outcome.stdout?.match(/^(\w+) ([\d.]+) (-?\d+)\s*$/);
      if (outcome.status !== 0 || line?.[1] !== test) {
        console.error(`${language.title}: the test '${test}' ended with code ${outcome.status}.\n${outcome.stdout}${outcome.stderr}`);
        process.exit(1);
      }
      language.times[test] = Math.min(language.times[test] ?? Infinity, Number(line[2]));
      language.results[test] = line[3];
    }
  }
}

const rows = [["Test", ...ready.map((language) => language.title)], ["---", ...ready.map(() => "---:")]];
let differs = false;
for (const test of tests) {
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
if (options.memory) {
  const runs = ready.flatMap((language) => tests.map((test) => [language.program(), test]));
  const peaks = peakMemory(runs);
  ready.forEach((language, index) => tests.forEach((test, place) => (language.memory[test] = peaks[index * tests.length + place])));
  console.log("\nMegabytes of memory, the most that each program had.\n");
  printTable([rows[0], rows[1], ...tests.map((test) => [test, ...ready.map((language) => (language.memory[test] / 1e6).toFixed(0))])]);
}
if (options.json) {
  writeFileSync(options.json, JSON.stringify({
    processor: cpus()[0].model.trim(),
    system: `${platform()} ${arch()}`,
    languages: ready.map(({ name, title, version, times, results, memory }) => ({ name, title, version, times, results, memory })),
  }, null, 2) + "\n");
}

process.exit(differs ? 1 : 0);
