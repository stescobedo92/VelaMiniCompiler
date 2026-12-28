// Fails when a NuGet or npm package is deprecated, or an npm package has a known vulnerability. A restore already fails for a
// vulnerable NuGet package, see NuGetAudit in Directory.Build.props.
//
//   dotnet restore Vela.slnx && node eng/tests/dependencies.mjs
import { spawnSync } from 'node:child_process';
import { readFileSync, realpathSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');

// Reviewed exceptions: the exact finding, and the last day on which it is accepted. xunit 2 has no known vulnerability, only
// tests use it, and xunit.v3 replaces it.
const exceptions = new Map(['xunit', 'xunit.assert', 'xunit.core', 'xunit.extensibility.core', 'xunit.extensibility.execution']
  .map(name => [`NuGet ${name} 2.9.3 is deprecated: Legacy`, '2027-06-30']));

// Reads the output of "dotnet list package --deprecated --format json".
export function deprecatedNuGet(report) {
  const found = new Set();
  for (const project of report.projects) {
    for (const framework of project.frameworks ?? []) {
      for (const item of [...framework.topLevelPackages ?? [], ...framework.transitivePackages ?? []]) {
        found.add(`NuGet ${item.id} ${item.resolvedVersion} is deprecated: ${item.deprecationReasons.join(', ')}`);
      }
    }
  }
  return [...found];
}

export async function readRegistry(address) {
  const answer = await fetch(address, { signal: AbortSignal.timeout(60_000) });
  if (!answer.ok) throw new Error(`${address} answered ${answer.status}.`);
  return answer.json();
}

// Asks the registry, because the lock file only has what was deprecated when npm added the package.
export async function deprecatedNpm(lock, read = readRegistry) {
  const packages = Object.entries(lock.packages).filter(([folder]) => folder !== '')
    .map(([folder, item]) => [item.name ?? folder.replace(/^.*node_modules\//, ''), item.version]);
  const found = [];
  for (let first = 0; first < packages.length; first += 20) {
    found.push(...await Promise.all(packages.slice(first, first + 20).map(async ([name, version]) => {
      const { deprecated, version: answered } = await read(`https://registry.npmjs.org/${name}/${version}`);
      if (answered !== version) throw new Error(`The registry gave no answer for npm ${name} ${version}.`);
      return deprecated ? `npm ${name} ${version} is deprecated: ${deprecated}` : null;
    })));
  }
  return found.filter(Boolean);
}

// Reads the output of "npm audit --json". npm also answers with JSON when it cannot reach the registry.
export function vulnerableNpm(report) {
  if (!report.vulnerabilities) throw new Error(`npm audit gave no result: ${report.message ?? JSON.stringify(report.error)}`);
  return Object.values(report.vulnerabilities).map(item => `npm ${item.name} ${item.range} has a vulnerability: ${item.severity}`);
}

// The findings without a valid exception, and the exceptions that nothing needs.
export function review(found, allowed, today) {
  const ended = found.filter(text => allowed.get(text) < today).map(text => `${text}. Its exception ended on ${allowed.get(text)}.`);
  const unused = [...allowed.keys()].filter(text => !found.includes(text)).map(text => `Remove the exception that nothing needs: ${text}`);
  return [...found.filter(text => !allowed.has(text)), ...ended, ...unused];
}

function run(command, options, folder, codes) {
  // On Windows npm is a script, which only a shell can start. All the options are constants.
  const shell = process.platform === 'win32' && command === 'npm';
  const result = spawnSync(command, options, { cwd: folder, encoding: 'utf8', maxBuffer: 1 << 28, shell });
  if (result.error) throw result.error;
  if (!codes.includes(result.status)) throw new Error(`${command} ${options.join(' ')} failed:\n${result.stdout}${result.stderr}`);
  return JSON.parse(result.stdout);
}

if (process.argv[1] && realpathSync(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const docs = path.join(root, 'docs');
  const nuget = deprecatedNuGet(run('dotnet', ['list', 'Vela.slnx', 'package', '--deprecated', '--include-transitive', '--format', 'json'], root, [0]));
  const npm = await deprecatedNpm(JSON.parse(readFileSync(path.join(docs, 'package-lock.json'), 'utf8')));
  // The exit code of npm is 1 when it finds something.
  const vulnerable = vulnerableNpm(run('npm', ['audit', '--package-lock-only', '--include=dev', '--json'], docs, [0, 1]));
  const problems = review([...nuget, ...npm, ...vulnerable], exceptions, new Date().toISOString().slice(0, 10));
  for (const problem of problems) console.error(problem);
  if (problems.length > 0) process.exit(1);
  console.log(`No new deprecated or vulnerable package. Reviewed exceptions: ${exceptions.size}.`);
}
