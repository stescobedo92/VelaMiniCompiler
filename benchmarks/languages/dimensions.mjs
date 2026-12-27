// Measures the dimensions that run.mjs does not: build times, executable size, process start,
// template sizes, language-server latency and package restore.
//
//   node benchmarks/languages/dimensions.mjs [--rounds 5] [--vela "dotnet vela.dll"] [--lsp "dotnet vela-lsp.dll"]
//                                            [--cores 5555] [--json results.json]
//
// Everything happens under artifacts/benchmarks/dimensions. The restore fixture is the benchmark
// package, which has no external dependencies, so restore times measure overhead only; the
// 50-package restore gates belong to Phase 5 of the master prompt.
import { spawn, spawnSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync, copyFileSync } from "node:fs";
import { cpus, platform, arch } from "node:os";
import { dirname, join, resolve, sep } from "node:path";
import { pathToFileURL } from "node:url";
import { exe, here, onCores, readOptions, run } from "./tools.mjs";
import { summarize } from "./statistics.mjs";

const options = readOptions({
  rounds: "5", cores: "", json: "",
  vela: process.env.VELA ?? "vela", lsp: process.env.VELA_LSP ?? "",
});
const rounds = Number(options.rounds);
if (!Number.isSafeInteger(rounds) || rounds < 1) throw new Error("Supply --rounds >= 1.");

const root = resolve(here, "../..");
const work = resolve(root, "artifacts/benchmarks/dimensions");
const velaCommand = options.vela.split(" ");
const timed = (action) => {
  const started = performance.now();
  const result = action();
  return { ms: performance.now() - started, result };
};
// Rule 2.4: never let a child reach the real ~/.vela. Respect variables the caller already set.
const velaEnv = {
  VELA_HOME: process.env.VELA_HOME ?? join(work, "home"),
  VELA_CACHE_DIR: process.env.VELA_CACHE_DIR ?? join(work, "cache"),
};
const vela = (args, extra) => run(velaCommand[0], [...velaCommand.slice(1), ...args], root, { ...velaEnv, ...extra });
const must = (outcome, what) => {
  if (outcome.status !== 0) throw new Error(`${what} failed (${outcome.status}).\n${outcome.stdout ?? ""}${outcome.stderr ?? outcome.error ?? ""}`);
  return outcome;
};
const clean = (folder) => {
  const target = resolve(folder);
  if (target !== work && !target.startsWith(`${work}${sep}`)) throw new Error(`Refusing to delete outside the work folder: ${target}`);
  rmSync(target, { recursive: true, force: true });
  mkdirSync(target, { recursive: true });
};
const findExe = (folder, hint) => {
  const exact = [];
  const any = [];
  const walk = (dir) => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      const path = join(dir, entry.name);
      if (entry.isDirectory()) walk(path);
      else if (entry.name.toLowerCase() === `${hint}${exe}`.toLowerCase()) exact.push(path);
      else if (exe !== "" && entry.name.toLowerCase().endsWith(exe)) any.push(path);
    }
  };
  walk(folder);
  const found = exact.length ? exact : any;
  if (!found.length) return { path: null, exact: false };
  return { path: found.sort((a, b) => statSync(b).size - statSync(a).size)[0], exact: exact.length > 0 };
};
const mustExe = (folder, hint) => {
  const located = findExe(folder, hint);
  if (!located.path) throw new Error(`No ${hint}${exe} under ${folder}`);
  return located.path;
};

mkdirSync(work, { recursive: true });
const report = { processor: cpus()[0].model.trim(), system: `${platform()} ${arch()}`, rounds, cores: options.cores };

// --- Build times, size and start, from examples/hello.vela -------------------
const helloDir = join(work, "hello");
const helloOut = join(work, "hello-out");
clean(helloDir);
const helloSource = join(helloDir, "main.vela");
copyFileSync(join(root, "examples/hello.vela"), helloSource);
clean(helloOut);
const cold = timed(() => must(vela(["build", helloSource, "--output", helloOut]), "cold build"));
const helloExe = mustExe(helloOut, "main");
const unchanged = timed(() => must(vela(["build", helloSource, "--output", helloOut]), "unchanged build"));
const original = readFileSync(helloSource, "utf8");
if (!original.includes("Hello, Vela!")) throw new Error("examples/hello.vela no longer contains the expected text; update the one-line edit.");
writeFileSync(helloSource, original.replace("Hello, Vela!", "Hello, Vela!!"));
const edited = timed(() => must(vela(["build", helloSource, "--output", helloOut]), "one-line-edit build"));
writeFileSync(helloSource, original);
const checkTimes = [];
for (let round = 0; round < rounds; round++) {
  checkTimes.push(timed(() => must(vela(["check", helloSource]), "vela check")).ms);
}
const starts = [];
for (let round = 0; round < rounds; round++) {
  starts.push(timed(() => {
    const [command, args] = onCores(options.cores, helloExe, []);
    const outcome = spawnSync(command, args, { encoding: "utf8", windowsHide: true });
    if (outcome.status !== 0) throw new Error(`hello exited ${outcome.status}: ${outcome.stdout}${outcome.stderr}`);
  }).ms);
}
report.hello = {
  coldBuildMs: cold.ms,
  unchangedBuildMs: unchanged.ms,
  oneLineEditBuildMs: edited.ms,
  check: summarize(checkTimes),
  executableBytes: statSync(helloExe).size,
  start: summarize(starts),
};

// --- Template sizes -----------------------------------------------------------
report.templates = {};
const templatesRoot = join(work, "templates");
clean(templatesRoot);
for (const template of ["console", "api", "gui"]) {
  const name = `sample-${template}`;
  const entry = {};
  try {
    must(vela(["new", template, name, "--output", templatesRoot]), `new ${template}`);
    const project = join(templatesRoot, name);
    const output = join(templatesRoot, `${name}-out`);
    const built = timed(() => must(vela(["build", project, "--output", output]), `build ${template}`));
    entry.buildMs = built.ms;
    const program = findExe(output, name.replaceAll("-", "_"));
    entry.executableBytes = program.path ? statSync(program.path).size : null;
    entry.executableExactName = program.exact;
    entry.outputBytes = 0;
    const addSizes = (dir) => {
      for (const item of readdirSync(dir, { withFileTypes: true })) {
        const path = join(dir, item.name);
        if (item.isDirectory()) addSizes(path);
        else entry.outputBytes += statSync(path).size;
      }
    };
    addSizes(output);
  } catch (error) {
    entry.error = String(error.message ?? error).split("\n").slice(0, 8).join("\n");
    console.error(`template ${template}: ${entry.error.split("\n")[0]}`);
  }
  report.templates[template] = entry;
}

// --- Restore (fixture with no external dependencies) --------------------------
const fixture = join(here, "vela");
const restoreCache = join(work, "restore-cache");
clean(restoreCache);
clean(join(work, "restore-home"));
const restoreEnv = { VELA_CACHE_DIR: restoreCache, VELA_HOME: join(work, "restore-home") };
const restoreCold = timed(() => must(vela(["package", "restore", fixture], restoreEnv), "cold restore"));
const restoreWarm = timed(() => must(vela(["package", "restore", fixture], restoreEnv), "warm restore"));
report.restore = { fixtureDependencies: 0, coldMs: restoreCold.ms, warmMs: restoreWarm.ms };

// --- Language server latency on a generated 50-file project -------------------
const editorProject = join(work, "editor-project");
clean(editorProject);
mkdirSync(join(editorProject, "src"), { recursive: true });
writeFileSync(join(editorProject, "vela.toml"), '[package]\nname = "editor.bench"\nversion = "1.0.0"\nkind = "application"\n');
const mainText = readFileSync(join(here, "vela/src/main.vela"), "utf8");
writeFileSync(join(editorProject, "src/main.vela"), mainText);
for (let index = 0; index < 49; index++) {
  writeFileSync(join(editorProject, `src/extra${index}.vela`), `fn generated${index}() -> Int {\n    return ${index};\n}\n`);
}

const defaultLsp = join(root, "src/Vela.LanguageServer/bin/Release/net10.0/vela-lsp.dll");
const lspCommand = options.lsp ? options.lsp.split(" ") : existsSync(defaultLsp) ? ["dotnet", defaultLsp] : ["vela-lsp"];
try {
  report.editor = await measureEditor(lspCommand, editorProject, mainText, rounds);
} catch (error) {
  report.editor = { files: 50, error: String(error.message ?? error).split("\n").slice(0, 8).join("\n") };
  console.error(`editor: ${report.editor.error.split("\n")[0]}`);
}

async function measureEditor(command, project, text, count) {
  const server = spawn(command[0], [...command.slice(1), "--stdio"], { cwd: project, windowsHide: true, env: { ...process.env, ...velaEnv } });
  server.stderr.on("data", () => {});
  server.on("error", (error) => {
    for (const notify of diagnosticsWaiters.splice(0)) notify.fail(error);
    for (const waiter of waiters.values()) waiter.fail(error);
    waiters.clear();
  });
  let buffer = Buffer.alloc(0);
  const waiters = new Map();
  const diagnosticsWaiters = [];
  server.stdout.on("data", (chunk) => {
    buffer = Buffer.concat([buffer, chunk]);
    for (;;) {
      const headerEnd = buffer.indexOf("\r\n\r\n");
      if (headerEnd < 0) return;
      const header = buffer.subarray(0, headerEnd).toString("ascii");
      const length = Number(/Content-Length: (\d+)/.exec(header)?.[1]);
      if (!Number.isSafeInteger(length) || buffer.length < headerEnd + 4 + length) return;
      const body = buffer.subarray(headerEnd + 4, headerEnd + 4 + length).toString("utf8");
      buffer = buffer.subarray(headerEnd + 4 + length);
      const message = JSON.parse(body);
      if (message.id !== undefined && waiters.has(message.id)) {
        waiters.get(message.id).done(message);
        waiters.delete(message.id);
      } else if (message.method === "textDocument/publishDiagnostics") {
        for (let index = diagnosticsWaiters.length - 1; index >= 0; index--) {
          if (diagnosticsWaiters[index].uri === message.params?.uri) diagnosticsWaiters.splice(index, 1)[0].done(message);
        }
      }
    }
  });
  let nextId = 0;
  const send = (payload) => {
    const body = JSON.stringify(payload);
    server.stdin.write(`Content-Length: ${Buffer.byteLength(body)}\r\n\r\n${body}`);
  };
  const request = (method, params) => new Promise((resolvePromise, reject) => {
    const id = ++nextId;
    const timer = setTimeout(() => reject(new Error(`LSP ${method} timed out`)), 30000);
    waiters.set(id, {
      done: (message) => {
        clearTimeout(timer);
        if (message.error) reject(new Error(`LSP ${method}: ${JSON.stringify(message.error)}`));
        else resolvePromise(message.result);
      },
      fail: (error) => { clearTimeout(timer); reject(error); },
    });
    send({ jsonrpc: "2.0", id, method, params });
  });
  const nextDiagnostics = (uri) => new Promise((resolvePromise, reject) => {
    const timer = setTimeout(() => reject(new Error("LSP diagnostics timed out")), 30000);
    diagnosticsWaiters.push({
      uri,
      done: (message) => { clearTimeout(timer); resolvePromise(message); },
      fail: (error) => { clearTimeout(timer); reject(error); },
    });
  });
  const timedAsync = async (action) => {
    const started = performance.now();
    await action();
    return performance.now() - started;
  };

  try {
    const rootUri = pathToFileURL(project).href;
    await request("initialize", { processId: null, rootUri, capabilities: {} });
    send({ jsonrpc: "2.0", method: "initialized", params: {} });
    const uri = pathToFileURL(join(project, "src/main.vela")).href;
    const firstDiagnostics = nextDiagnostics(uri);
    const openMs = await timedAsync(async () => {
      send({ jsonrpc: "2.0", method: "textDocument/didOpen", params: { textDocument: { uri, languageId: "vela", version: 1, text } } });
      await firstDiagnostics;
    });
    const offset = text.indexOf("fib");
    const before = text.slice(0, offset);
    const position = { line: before.split("\n").length - 1, character: offset - (before.lastIndexOf("\n") + 1) + 1 };
    const hover = [];
    const completion = [];
    let hoverNulls = 0;
    let completionNulls = 0;
    for (let round = 0; round < count; round++) {
      hover.push(await timedAsync(async () => { if (await request("textDocument/hover", { textDocument: { uri }, position }) === null) hoverNulls++; }));
      completion.push(await timedAsync(async () => { if (await request("textDocument/completion", { textDocument: { uri }, position }) === null) completionNulls++; }));
    }
    const secondDiagnostics = nextDiagnostics(uri);
    const changeMs = await timedAsync(async () => {
      send({ jsonrpc: "2.0", method: "textDocument/didChange", params: { textDocument: { uri, version: 2 }, contentChanges: [{ text: `${text}\n` }] } });
      await secondDiagnostics;
    });
    await request("shutdown", {});
    send({ jsonrpc: "2.0", method: "exit" });
    return { files: 50, diagnosticsAfterOpenMs: openMs, diagnosticsAfterChangeMs: changeMs, hover: summarize(hover), completion: summarize(completion), hoverNulls, completionNulls };
  } finally {
    server.kill();
  }
}

// --- Report -------------------------------------------------------------------
console.log(`${report.processor}, ${report.system}. Dimensions over ${rounds} rounds.`);
console.log(`hello: cold ${report.hello.coldBuildMs.toFixed(0)} ms, unchanged ${report.hello.unchangedBuildMs.toFixed(0)} ms, edit ${report.hello.oneLineEditBuildMs.toFixed(0)} ms, check median ${report.hello.check.median.toFixed(1)} ms, exe ${report.hello.executableBytes} bytes, start median ${report.hello.start.median.toFixed(1)} ms.`);
for (const [name, entry] of Object.entries(report.templates)) {
  console.log(`template ${name}: ${entry.error ? "failed (see JSON)" : `exe ${entry.executableBytes} bytes, output ${entry.outputBytes} bytes, build ${entry.buildMs.toFixed(0)} ms`}.`);
}
console.log(`restore (no dependencies): cold ${report.restore.coldMs.toFixed(0)} ms, warm ${report.restore.warmMs.toFixed(0)} ms.`);
console.log(report.editor.error
  ? "editor (50 files): failed (see JSON)."
  : `editor (50 files): hover p95 ${report.editor.hover.p95.toFixed(1)} ms, completion p95 ${report.editor.completion.p95.toFixed(1)} ms, diagnostics after change ${report.editor.diagnosticsAfterChangeMs.toFixed(1)} ms.`);
if (options.json) writeFileSync(options.json, `${JSON.stringify(report, null, 2)}\n`);
