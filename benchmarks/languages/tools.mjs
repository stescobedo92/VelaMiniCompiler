// What the two comparisons share: options, the search for compilers and the way to run a program on some processor cores.
import { spawnSync } from "node:child_process";
import { delimiter, dirname, join, resolve } from "node:path";
import { platform } from "node:os";
import { fileURLToPath } from "node:url";

export const here = dirname(fileURLToPath(import.meta.url));
export const output = resolve(here, "../../artifacts/benchmarks/languages");
export const isWindows = platform() === "win32";
export const exe = isWindows ? ".exe" : "";

export function readOptions(options) {
  for (let index = 2; index < process.argv.length; index += 2) {
    const name = process.argv[index].replace(/^--/, "");
    if (!(name in options) || process.argv[index + 1] === undefined) {
      console.error(`Unknown or incomplete option '${process.argv[index]}'. Options: ${Object.keys(options).map((key) => `--${key}`).join(", ")}.`);
      process.exit(2);
    }
    options[name] = process.argv[index + 1];
  }
  return options;
}

export const environment = { ...process.env };
if (isWindows) {
  // The native compiler of .NET looks for the Visual Studio linker with the tools of its installer.
  const path = Object.keys(environment).find((key) => key.toUpperCase() === "PATH") ?? "Path";
  environment[path] += delimiter + join(process.env["ProgramFiles(x86)"] ?? "C:\\Program Files (x86)", "Microsoft Visual Studio", "Installer");
}

export function run(command, args, folder = here) {
  return spawnSync(command, args, { cwd: folder, env: environment, encoding: "utf8", windowsHide: true, maxBuffer: 1 << 26 });
}

/** Returns the command that runs a program on the chosen processor cores. Mixing fast and slow cores changes the times. */
export function onCores(cores, program, args) {
  if (!cores) {
    return [program, args];
  }
  return isWindows
    ? ["cmd", ["/d", "/c", "start", "/b", "/wait", "/high", "/affinity", cores, program, ...args]]
    : ["taskset", [`0x${cores}`, program, ...args]];
}

export const printTable = (table) => console.log(table.map((row) => `| ${row.join(" | ")} |`).join("\n"));
