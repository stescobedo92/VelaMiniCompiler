import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { appendFileSync, mkdirSync, mkdtempSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';
import { compare, createSbom, listFiles, readPackages } from './sbom.mjs';

const runtime = 'linux-x64';
const nativeRuntime = 'Microsoft.NETCore.App.Runtime.NativeAOT.linux-x64';
const emptySha256 = 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855';
let work;

beforeEach(() => { work = mkdtempSync(path.join(tmpdir(), 'vela-sbom-')); });
afterEach(() => rmSync(work, { recursive: true, force: true }));

function write(name, content = '') {
  const file = path.join(work, name);
  mkdirSync(path.dirname(file), { recursive: true });
  writeFileSync(file, content);
  return file;
}

function cache(id, version, licence = '<license type="expression">MIT</license>') {
  const name = id.toLowerCase();
  write(`cache/${name}/${version}/${name}.nuspec`, `<package><metadata>${licence}</metadata></package>`);
  write(`cache/${name}/${version}/${name}.${version}.nupkg.sha512`, Buffer.from(id).toString('base64'));
}

function assets(downloads) {
  for (const [id, version] of [['Library', '1.0.0'], ['Library.Core', '1.1.0'], [nativeRuntime, '10.0.5'], ['Microsoft.DotNet.ILCompiler', '10.0.5']]) {
    cache(id, version);
  }
  const target = {
    'Library/1.0.0': { type: 'package', dependencies: { 'Library.Core': '1.0.0', 'Not.Resolved': '1.0.0' } },
    'Library.Core/1.1.0': { type: 'package' },
    'Microsoft.DotNet.ILCompiler/10.0.5': { type: 'package' },
    'Vela.Core/0.1.0': { type: 'project' },
  };
  return write('project.assets.json', JSON.stringify({
    targets: { 'net10.0': target, [`net10.0/${runtime}`]: target },
    packageFolders: { [path.join(work, 'cache')]: {} },
    project: { frameworks: { 'net10.0': { downloadDependencies: downloads } } },
  }));
}

const withNativeRuntime = [
  { name: nativeRuntime, version: '[10.0.5, 10.0.5]' },
  { name: 'Microsoft.AspNetCore.App.Runtime.linux-x64', version: '[10.0.5, 10.0.5]' },
];

function sbomOf(...names) {
  return createSbom({
    version: '1.2.3',
    runtime,
    files: names.map(name => ({ name, sha256: emptySha256 })),
    included: [],
    optional: [],
  });
}

test('lists the packages of a program, with the native runtime and the resolved versions', () => {
  const packages = readPackages(assets(withNativeRuntime), runtime);
  assert.deepEqual(packages.map(({ id }) => id), ['Library', 'Library.Core', 'Microsoft.DotNet.ILCompiler', nativeRuntime]);
  assert.deepEqual(packages[0].dependencies, ['pkg:nuget/Library.Core@1.1.0']);
  assert.equal(packages[0].licence, 'MIT');
  assert.equal(packages[0].sha512, Buffer.from('Library').toString('hex'));
  assert.equal(packages.at(-1).version, '10.0.5');
});

test('fails instead of leaving out the native runtime', () => {
  assert.throws(() => readPackages(assets([]), runtime), /does not name the native runtime/);
});

test('fails for a project that was not published for the runtime', () => {
  assert.throws(() => readPackages(assets(withNativeRuntime), 'win-x64'), /has no target for win-x64/);
});

test('fails for a package that is not in the cache', () => {
  const file = assets(withNativeRuntime);
  rmSync(path.join(work, 'cache/library'), { recursive: true });
  assert.throws(() => readPackages(file, runtime), /Library 1\.0\.0 is not in the NuGet cache/);
});

test('separates what the programs contain, what a build can download, and the build tools', () => {
  const included = readPackages(assets(withNativeRuntime), runtime);
  const optional = [included[0], { id: 'Driver', version: '2.0.0', dependencies: [], sha512: '00' }];
  const sbom = createSbom({ version: '1.2.3', runtime, files: [], included, optional });
  const scopes = Object.fromEntries(sbom.components.map(({ name, scope }) => [name, scope]));
  assert.deepEqual(scopes, {
    Driver: 'optional',
    Library: 'required',
    'Library.Core': 'required',
    'Microsoft.DotNet.ILCompiler': 'excluded',
    [nativeRuntime]: 'required',
  });
  assert.equal(new Set(sbom.components.map(component => component['bom-ref'])).size, sbom.components.length);
  assert.equal(sbom.dependencies.find(({ ref }) => ref === 'vela').dependsOn.length, 5);
});

test('accepts an installation with the listed files', () => {
  write('install/vela');
  write('install/runtime/a.cs');
  const sbom = sbomOf('runtime/a.cs', 'vela', 'vela.dbg');
  assert.deepEqual(compare(sbom, path.join(work, 'install'), false), []);
  assert.deepEqual(compare(sbom, path.join(work, 'install'), true), ["'vela.dbg' is missing."]);
});

test('finds a planted file and a changed file', () => {
  write('install/vela', 'changed');
  write('install/runtime/planted.targets');
  assert.deepEqual(compare(sbomOf('vela'), path.join(work, 'install'), false), [
    "'runtime/planted.targets' is not in the inventory.",
    "'vela' does not have the content in the inventory.",
  ]);
});

test('does not accept an empty inventory or an empty installation', () => {
  const folder = path.join(work, 'install');
  mkdirSync(folder);
  assert.deepEqual(compare(sbomOf('vela'), folder, false), [`'${folder}' has no files.`]);
  assert.deepEqual(compare(sbomOf(), folder, false), ['The inventory lists no files.']);
});

test('rejects a link in an installation', { skip: process.platform === 'win32' && 'needs a privilege on Windows' }, () => {
  write('install/vela');
  symlinkSync('/etc/passwd', path.join(work, 'install/link'));
  assert.throws(() => listFiles(path.join(work, 'install')), /'link' is not a regular file/);
});

test('the command reports a difference with its exit code', () => {
  write('install/vela');
  const sbom = write('vela.cdx.json', JSON.stringify(sbomOf('vela')));
  const check = (...options) =>
    spawnSync(process.execPath, [path.join(import.meta.dirname, 'sbom.mjs'), 'check', sbom, path.join(work, 'install'), ...options], { encoding: 'utf8' });
  assert.equal(check().status, 0);
  assert.equal(check('--complete').status, 0);
  assert.equal(check('--other').status, 2);
  appendFileSync(path.join(work, 'install/vela'), 'x');
  const changed = check();
  assert.equal(changed.status, 1);
  assert.match(changed.stderr, /'vela' does not have the content in the inventory/);
  write('install/vela');
  write('vela.cdx.json', JSON.stringify(sbomOf('vela', 'vela.dbg')));
  assert.equal(check().status, 0);
  const incomplete = check('--complete');
  assert.equal(incomplete.status, 1);
  assert.match(incomplete.stderr, /'vela\.dbg' is missing/);
});
