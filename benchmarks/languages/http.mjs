// Starts the same HTTP server written in Vela, Go, Rust and C# and asks each one for the same paths.
//
//   node benchmarks/languages/http.mjs [--seconds 5] [--connections 64] [--only vela,go] [--bombardier bombardier]
//                                      [--server-cores ff] [--client-cores ff00] [--vela "dotnet vela.dll"] [--json results.json]
//
// It needs the load generator bombardier, https://github.com/codesenberg/bombardier. The server and the generator must run on
// different processor cores, or they take time from each other. A language whose compiler is not installed is left out.
import { spawn } from "node:child_process";
import { copyFileSync, mkdirSync, writeFileSync } from "node:fs";
import { cpus, platform, arch } from "node:os";
import { join } from "node:path";
import { environment, exe, here, isWindows, onCores, output, printTable, readOptions, run, savedProgram } from "./tools.mjs";
import { httpMeasurements } from "./statistics.mjs";

const options = readOptions({
  seconds: "5", connections: "64", only: "", bombardier: "bombardier", "server-cores": "", "client-cores": "",
  vela: process.env.VELA ?? "vela", json: "", "vela-executable": "",
});
const address = "http://127.0.0.1:18090";
const body = '{"id":7,"name":"item","price":2.5,"tags":["a","b"]}';
const tests = [
  { name: "text", method: "GET", path: "/plain", expected: (text) => text === "Hello, World!" },
  { name: "list as JSON", method: "GET", path: "/items", expected: (text) => JSON.parse(text).length === 10 },
  { name: "part of the path", method: "GET", path: "/items/42", expected: (text) => text === "42" },
  { name: "JSON in and out", method: "POST", path: "/items", expected: (text) => JSON.stringify(JSON.parse(text)) === body },
];

const [velaCommand, ...velaArguments] = options.vela.split(" ");
const folder = (name) => join(output, "http", name);
const program = (name) => join(folder(name), name + exe);
const languages = [
  {
    name: "vela",
    title: "Vela",
    version: () => run(velaCommand, [...velaArguments, "--version"]),
    build: () => run(velaCommand, [...velaArguments, "build", join(here, "http", "vela"), "--output", folder("vela")]),
    program: join(folder("vela"), "main" + exe),
  },
  {
    name: "go",
    title: "Go, net/http",
    version: () => run("go", ["version"]),
    build: () => run("go", ["build", "-o", program("go"), "."], join(here, "http", "go")),
  },
  {
    name: "rust",
    title: "Rust, axum",
    version: () => run("cargo", ["--version"]),
    build: () => {
      const target = join(folder("rust"), "target");
      const build = run("cargo", ["build", "--release", "--locked", "--target-dir", target], join(here, "http", "rust"));
      if (build.status === 0) {
        copyFileSync(join(target, "release", "server" + exe), program("rust"));
      }
      return build;
    },
  },
  {
    name: "csharp",
    title: "C#, ASP.NET Core",
    version: () => run("dotnet", ["--version"]),
    build: () => run("dotnet", ["publish", "csharp.csproj", "-c", "Release", "-o", folder("csharp"), "--nologo", "-v", "q"], join(here, "http", "csharp")),
  },
];

async function ready() {
  for (let attempt = 0; attempt < 200; attempt++) {
    try {
      return (await fetch(address + "/plain")).ok;
    } catch {
      await new Promise((done) => setTimeout(done, 50));
    }
  }
  return false;
}

/** Stops the server that listens, which is a child of the command that chose its processor cores. */
function stop(server) {
  if (isWindows) {
    run("taskkill", ["/pid", String(server.pid), "/t", "/f"]);
  } else {
    server.kill("SIGKILL");
  }
}

function load(test, seconds) {
  const post = test.method === "POST" ? ["-b", body, "-H", "Content-Type: application/json"] : [];
  const outcome = run(...onCores(options["client-cores"], options.bombardier, [
    "-c", options.connections, "-d", `${seconds}s`, "-m", test.method, "-o", "json", "-p", "r", "-l", ...post, address + test.path,
  ]));
  if (outcome.status !== 0) {
    throw new Error(`The load generator failed. Give its path with --bombardier.\n${outcome.stdout}${outcome.stderr}${outcome.error ?? ""}`);
  }
  return JSON.parse(outcome.stdout.slice(outcome.stdout.indexOf("{"))).result;
}

const chosen = options.only.split(",").filter(Boolean);
const measured = [];
for (const language of languages.filter((candidate) => chosen.length === 0 || chosen.includes(candidate.name))) {
  const binary = language.name === "vela" && options["vela-executable"] && savedProgram(options["vela-executable"], options.json);
  const version = binary ? { status: 0, stdout: binary } : language.version();
  if (version.status !== 0) {
    console.error(`${language.title}: its compiler is not installed, so it is left out.`);
    continue;
  }
  mkdirSync(folder(language.name), { recursive: true });
  const build = binary ? { status: 0 } : language.build();
  if (build.status !== 0) {
    console.error(`${language.title}: the program does not compile.\n${build.stdout ?? ""}${build.stderr ?? build.error}`);
    process.exit(1);
  }

  const [command, args] = onCores(options["server-cores"], binary || language.program || program(language.name), []);
  const server = spawn(command, args, { stdio: "ignore", env: environment, windowsHide: true });
  try {
    if (!(await ready())) {
      throw new Error("the server does not answer.");
    }
    const results = {};
    for (const test of tests) {
      const answer = await fetch(address + test.path, test.method === "POST"
        ? { method: "POST", body, headers: { "Content-Type": "application/json" } }
        : {});
      const text = await answer.text();
      if (!answer.ok || !test.expected(text)) {
        throw new Error(`'${test.method} ${test.path}' gave ${answer.status} ${text}`);
      }
      load(test, 2);
      const result = load(test, Number(options.seconds));
      results[test.name] = httpMeasurements(result);
    }
    measured.push({ name: language.name, title: language.title, version: version.stdout.trim().split(/\r?\n/)[0], results });
  } catch (error) {
    console.error(`${language.title}: ${error.message}`);
    process.exitCode = 1;
  } finally {
    stop(server);
    await new Promise((done) => setTimeout(done, 500));
  }
}

if (!measured.length) {
  throw new Error("No server completed the HTTP benchmark.");
}
console.log(`${cpus()[0].model.trim()}, ${platform()} ${arch()}. ${options.connections} connections, ${options.seconds} seconds for each test.`);
for (const language of measured) {
  console.log(`- ${language.title}: ${language.version}`);
}
const table = (title, value) => {
  console.log(`\n${title}\n`);
  printTable([
    ["Test", ...measured.map((language) => language.title)],
    ["---", ...measured.map(() => "---:")],
    ...tests.map((test) => [test.name, ...measured.map((language) => value(language.results[test.name]))]),
  ]);
};
table("Thousands of requests per second, more is better.", (result) => (result.requestsPerSecond / 1000).toFixed(0));
table("Median latency in milliseconds, less is better.", (result) => result.medianMs.toFixed(2));
table("Milliseconds in which 95 of 100 requests end, less is better.", (result) => result.p95Ms.toFixed(2));
table("Milliseconds in which 99 of 100 requests end, less is better.", (result) => result.slowest1PercentMs.toFixed(2));
if (options.json) {
  writeFileSync(options.json, JSON.stringify({
    processor: cpus()[0].model.trim(), system: `${platform()} ${arch()}`,
    connections: Number(options.connections), seconds: Number(options.seconds),
    serverCores: options["server-cores"], clientCores: options["client-cores"], languages: measured,
  }, null, 2) + "\n");
}
