import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { deprecatedNpm, deprecatedNuGet, readRegistry, review, vulnerableNpm } from './dependencies.mjs';

const old = { id: 'Old.Library', resolvedVersion: '1.0.0', deprecationReasons: ['Legacy'] };
const text = 'NuGet Old.Library 1.0.0 is deprecated: Legacy';
const report = (...frameworks) => ({ projects: [{ path: 'clean.csproj' }, { path: 'a.csproj', frameworks }] });

test('finds deprecated direct and transitive NuGet packages, once each', () => {
  assert.deepEqual(deprecatedNuGet(report({ topLevelPackages: [old] }, { topLevelPackages: [old] })), [text]);
  assert.deepEqual(deprecatedNuGet(report({ transitivePackages: [old] })), [text]);
  assert.deepEqual(deprecatedNuGet(report()), []);
});

test('asks the registry for deprecated npm packages, also below another package and with another name', async () => {
  const lock = { packages: { '': {}, 'node_modules/a/node_modules/@b/c': { version: '2.0.0' }, 'node_modules/e': { name: 'f', version: '3.0.0' } } };
  const others = Object.fromEntries(Array.from({ length: 30 }, (_, index) => [`node_modules/x${index}`, { version: '1.0.0' }]));
  const answers = { 'https://registry.npmjs.org/@b/c/2.0.0': 'Use d', 'https://registry.npmjs.org/f/3.0.0': 'Old' };
  const asked = [];
  const read = async address => { asked.push(address); return { version: path.basename(address), deprecated: answers[address] }; };
  assert.deepEqual(await deprecatedNpm({ packages: { ...others, ...lock.packages } }, read), ['npm @b/c 2.0.0 is deprecated: Use d', 'npm f 3.0.0 is deprecated: Old']);
  assert.equal(new Set(asked).size, 32);
  await assert.rejects(deprecatedNpm(lock, async () => { throw new Error('no answer'); }), /no answer/);
  await assert.rejects(deprecatedNpm(lock, async () => ({ message: 'busy' })), /no answer for npm @b\/c 2\.0\.0/);
});

test('finds vulnerable npm packages and refuses an answer without a result', () => {
  const vite = { name: 'vite', severity: 'high', range: '<=6.4.1' };
  assert.deepEqual(vulnerableNpm({ vulnerabilities: { vite } }), ['npm vite <=6.4.1 has a vulnerability: high']);
  assert.deepEqual(vulnerableNpm({ vulnerabilities: {} }), []);
  assert.throws(() => vulnerableNpm({ message: 'request failed', error: {} }), /request failed/);
});

test('an exception covers one finding until its date', () => {
  const allowed = new Map([[text, '2027-01-31']]);
  assert.deepEqual(review([text], allowed, '2027-01-31'), []);
  assert.deepEqual(review([text], allowed, '2027-02-01'), [`${text}. Its exception ended on 2027-01-31.`]);
  assert.deepEqual(review([text], new Map(), '2027-01-01'), [text]);
  for (const change of [{ resolvedVersion: '1.0.1' }, { deprecationReasons: ['Legacy', 'CriticalBugs'] }]) {
    const [other] = deprecatedNuGet(report({ topLevelPackages: [{ ...old, ...change }] }));
    assert.deepEqual(review([other], allowed, '2027-01-01'), [other, `Remove the exception that nothing needs: ${text}`]);
  }
});

test('refuses an answer of the registry that is not a package', async () => {
  const server = createServer((request, response) => response.writeHead(request.url === '/a/1.0.0' ? 200 : 404).end('{"version":"1.0.0"}'));
  await new Promise(resolve => { server.listen(0, '127.0.0.1', resolve); });
  const address = `http://127.0.0.1:${server.address().port}`;
  try {
    assert.deepEqual(await readRegistry(`${address}/a/1.0.0`), { version: '1.0.0' });
    await assert.rejects(readRegistry(`${address}/b/1.0.0`), /\/b\/1\.0\.0 answered 404/);
  } finally {
    server.close();
  }
});

test('the command shows the problems and fails', { skip: process.platform === 'win32' && 'needs programs that are scripts' }, () => {
  const work = mkdtempSync(path.join(tmpdir(), 'vela-dependencies-'));
  try {
    for (const folder of ['bin', 'docs', 'eng/tests']) mkdirSync(path.join(work, folder), { recursive: true });
    // The command, with an exception of its own.
    const source = readFileSync(path.join(import.meta.dirname, 'dependencies.mjs'), 'utf8');
    const changed = source.replace(/^const exceptions = [^]*?;\n/m, `const exceptions = new Map([['${text}', '9999-12-31']]);\n`);
    assert.notEqual(changed, source);
    writeFileSync(path.join(work, 'eng/tests/dependencies.mjs'), changed);
    writeFileSync(path.join(work, 'docs/package-lock.json'), '{"packages":{"":{},"node_modules/a":{"version":"1.0.0"}}}');
    // Programs that answer with a file, in the place of dotnet and npm, when they get the option that finds everything.
    for (const [name, option] of [['dotnet', '--include-transitive'], ['npm', '--include=dev']]) {
      writeFileSync(path.join(work, 'bin', name), `#!/bin/sh\ncase "$*" in *${option}*) cat "${work}/${name}.json";; *) exit 9;; esac\n`, { mode: 0o755 });
    }
    writeFileSync(path.join(work, 'registry.mjs'),
      "import { readFileSync } from 'node:fs';\nglobalThis.fetch = async () => new Response(readFileSync(new URL('registry.json', import.meta.url)));\n");
    const run = (packages, deprecated, vulnerabilities) => {
      writeFileSync(path.join(work, 'dotnet.json'), JSON.stringify(report({ topLevelPackages: packages })));
      writeFileSync(path.join(work, 'npm.json'), JSON.stringify({ vulnerabilities }));
      writeFileSync(path.join(work, 'registry.json'), JSON.stringify({ version: '1.0.0', deprecated }));
      return spawnSync(process.execPath, ['--import', path.join(work, 'registry.mjs'), path.join(work, 'eng/tests/dependencies.mjs')],
        { encoding: 'utf8', env: { ...process.env, PATH: `${work}/bin:${process.env.PATH}` } });
    };
    const clean = run([old], undefined, {});
    assert.equal(clean.status, 0, clean.stderr);
    for (const [found, problem] of [
      [run([old, { ...old, id: 'New.Library' }], undefined, {}), 'NuGet New.Library 1.0.0 is deprecated: Legacy'],
      [run([old], 'Use b', {}), 'npm a 1.0.0 is deprecated: Use b'],
      [run([old], undefined, { vite: { name: 'vite', severity: 'high', range: '<=6.4.1' } }), 'npm vite <=6.4.1 has a vulnerability: high'],
    ]) {
      assert.equal(found.status, 1);
      assert.equal(found.stderr, `${problem}\n`);
    }
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
});
