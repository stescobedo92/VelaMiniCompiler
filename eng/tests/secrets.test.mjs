import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { generateKeyPairSync, randomBytes, randomInt } from 'node:crypto';
import { cpSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';
import { findSecrets } from './secrets.mjs';

// New values that are never shown or written to this repository.
const token = `ghp_${randomBytes(18).toString('hex')}`;
// This format ends at the next letter or digit. Different characters, because gitleaks ignores a value that repeats a few.
const letters = [...'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'];
const awsKey = `AKIA${Array.from({ length: 16 }, () => letters.splice(randomInt(letters.length), 1)[0]).join('')}`;
const key = generateKeyPairSync('rsa', { modulusLength: 4096 }).privateKey.export({ type: 'pkcs8', format: 'pem' });

// A git hook sets these variables, and then git uses the repository of the hook.
for (const name of Object.keys(process.env)) if (name.startsWith('GIT_')) delete process.env[name];

let work;

function git(options, input) {
  const result = spawnSync('git', ['-C', work, ...options], { input, encoding: 'utf8' });
  assert.equal(result.status, 0, result.stderr);
  return result.stdout.trim();
}

function commit(files, message = 'Change', parents = ['refs/heads/main^0']) {
  const [parent, ...merged] = parents;
  const data = content => Buffer.concat([Buffer.from(`data ${Buffer.byteLength(content)}\n`), Buffer.from(content), Buffer.from('\n')]);
  git(['fast-import', '--quiet', '--force'], Buffer.concat([
    Buffer.from('commit refs/heads/main\ncommitter Test <test@example.invalid> 0 +0000\n'), data(message),
    Buffer.from([...(parent ? [`from ${parent}\n`] : []), ...merged.map(id => `merge ${id}\n`)].join('')),
    ...Object.entries(files).flatMap(([name, content]) =>
      content === null ? [Buffer.from(`D ${name}\n`)] : [Buffer.from(`M 100644 inline ${name}\n`), data(content)]),
  ]));
  git(['read-tree', 'HEAD']);
  return git(['rev-parse', 'HEAD']);
}

function finds(...expected) {
  const found = findSecrets(work);
  assert.equal(found.length, expected.length, found.join('\n'));
  expected.forEach((pattern, index) => assert.match(found[index], pattern));
  assert.ok(!found.join('\n').includes(token), 'the report shows the secret');
}

beforeEach(() => {
  work = mkdtempSync(path.join(tmpdir(), 'vela-history-'));
  git(['init', '--quiet', '--initial-branch=main']);
  commit({ 'settings.txt': 'name=vela' }, 'Add', []);
});
afterEach(() => rmSync(work, { recursive: true, force: true }));

test('accepts a history without secrets, also with a submodule', () => {
  git(['update-index', '--add', '--cacheinfo', `160000,${'1'.repeat(40)},module`]);
  finds();
});

test('finds a secret in the files that gitleaks skips, and ignores the exceptions in them', () => {
  const names = ['.gitleaks.toml', 'image.svg', 'node_modules/a.js', 'package-lock.json', 'program.exe'];
  commit({ ...Object.fromEntries(names.map(name => [name, `${name} ${token} # gitleaks:allow`])), '.gitattributes': '* -diff', '.gitleaksignore': '0:github-pat:1' });
  const found = findSecrets(work).join('\n');
  for (const name of names) assert.match(found, new RegExp(`^github-pat: object [0-9a-f]{40}, "${name.replaceAll('.', '\\.')}"$`, 'm'));
});

test('finds a secret in the index', () => {
  writeFileSync(path.join(work, 'new.txt'), token);
  git(['add', 'new.txt']);
  finds(/^github-pat: object \w+, "new\.txt"$/);
});

test('finds a secret in UTF-16 and UTF-32 text, between zeros and after the marks of an archive or a program', () => {
  const contents = [Buffer.from(token, 'utf16le'), [...token].join('\0\0\0'), Buffer.from(`${awsKey}\0NEXT`, 'utf16le'), `AWS_ACCESS_KEY_ID=${awsKey}\0HOME=/root\0`, `${'x'.repeat(257)}ustar ${token}`, `PK\x03\x04 ${token}`, `MZ ${token}`,
    `%PDF-1.7 ${token}`, `${'x'.repeat(32_769 - 600)}CD001 ${token}`];
  for (const content of contents) commit({ file: content });
  assert.equal(findSecrets(work).length, contents.length);
});

test('finds a secret in any place of a long file', () => {
  const line = `${'x'.repeat(63)}\n`;
  // Around the ends of the parts of this scan and of gitleaks, and at the end of the file.
  const places = [...Array.from({ length: 16 }, (_, index) => 740 + 25 * index), 1400, 3000];
  for (const before of places) commit({ 'long.txt': `${line.repeat(before)}${key}${line.repeat(3000 - before)}` });
  // A PGP key with several subkeys, at the end of the first part.
  const mark = 'PGP PRIVATE KEY BLOCK-----\n';
  const pgp = `-----BEGIN ${mark}${randomBytes(10_400).toString('base64')}\n-----END ${mark}`;
  commit({ 'long.txt': `${line.repeat(800)}${pgp}${line.repeat(800)}` });
  const found = findSecrets(work);
  assert.equal(found.length, places.length + 1);
  assert.match(found[0], /^private-key: object \w+, "long\.txt"$/);
});

test('finds a secret that a later commit removed', () => {
  commit({ 'src/app/settings.txt': token }, 'Add', []);
  commit({ 'src/app/settings.txt': 'name=vela' });
  finds(/^github-pat: object \w+, "src\/app\/settings\.txt"$/);
});

test('finds a secret that only a merge commit has', () => {
  const base = git(['rev-parse', 'HEAD']);
  const left = commit({ 'left.txt': 'left' });
  const right = commit({ 'right.txt': 'right' }, 'Right', [base]);
  commit({ 'left.txt': 'left', 'settings.txt': token }, 'Merge', [right, left]);
  commit({ 'settings.txt': 'name=vela' });
  finds(/^github-pat: object \w+, "settings\.txt"$/);
});

test('finds a secret in a message and in the name of a file', () => {
  const id = commit({ 'settings.txt': 'name=1' }, `Use ${token}`);
  finds(new RegExp(`^github-pat: object ${id}, "commit ${id}"$`));
  commit({ [`${token}/settings.txt`]: token });
  finds(/^github-pat: object \w+$/, /^github-pat: object \w+$/, /^github-pat: the name of a file$/);
});

test('finds the files that the rules know by their name, also after a new name', () => {
  commit({ 'signing.txt': 'binary' });
  commit({ 'signing.txt': null, 'signing.pfx': 'binary' });
  finds(/^pkcs12-file: object \w+, "signing\.pfx", "signing\.txt"$/);
  const password = randomBytes(9).toString('hex');
  const manifest = `kind: Secret\ndata:\n  password: ${Buffer.from(password).toString('base64')}\n`;
  const files = {
    'a.jks': ['key-file', 'key 1'], 'a.pvk': ['key-file', 'key 2'], 'a.SNK': ['key-file', 'key 3'], 'a.p12': ['pkcs12-file', 'key 4'],
    'a.hcl': ['hashicorp-tf-password', `password = "${password}"`], 'a.tf': ['hashicorp-tf-password', `administrator_login_password = "${password}"`],
    'a.php': ['freemius-secret-key', `$config = array('secret_key' => 'sk_${randomBytes(15).toString('hex').slice(0, 29)}');`],
    'a.yaml': ['kubernetes-secret-yaml', `apiVersion: v1\n${manifest}`], 'a.yml': ['kubernetes-secret-yaml', manifest],
    'NuGet.config': ['nuget-config-password', `<add key="ClearTextPassword" value="${password}" />`],
  };
  commit(Object.fromEntries(Object.entries(files).map(([name, [, content]]) => [name, content])));
  const found = findSecrets(work).join('\n');
  for (const [name, [rule]] of Object.entries(files)) assert.match(found, new RegExp(`^${rule}: object \\w+, "${name}"$`, 'm'));
});

test('fails when git or gitleaks cannot read everything', () => {
  const id = git(['hash-object', '-w', '--stdin'], 'lost');
  commit({ 'lost.txt': 'lost' });
  rmSync(path.join(work, '.git/objects', id.slice(0, 2), id.slice(2)));
  assert.throws(() => findSecrets(work), new RegExp(`git cannot read the object ${id}`));
  const tree = commit({ 'folder/a.txt': 'a' }) && git(['rev-parse', 'HEAD:folder']);
  commit({ 'folder/a.txt': 'b' });
  const lost = path.join(work, '.git/objects', tree.slice(0, 2), tree.slice(2));
  cpSync(lost, `${lost}.copy`);
  rmSync(lost, { force: true });
  assert.throws(() => findSecrets(work), /^Error: git diff-tree: /);
  cpSync(`${lost}.copy`, lost);

  const copy = path.join(work, 'copy');
  mkdirSync(copy);
  commit({ 'lost.txt': 'found' });
  git(['clone', '--quiet', '--depth=1', `file://${work}`, copy]);
  assert.throws(() => findSecrets(copy), /The history is not complete/);
});

for (const [name, script] of [['is missing', null], ['fails', 'exit 1'], ['finds nothing', 'exit 0'], ['does not find the planted token', 'for report; do :; done; echo "[]" > "$report"; exit 3']]) {
  test(`fails when gitleaks ${name}`, () => {
    const real = process.env.GITLEAKS;
    process.env.GITLEAKS = path.join(work, 'gitleaks');
    if (script) writeFileSync(process.env.GITLEAKS, `#!/bin/sh\n${script}\n`, { mode: 0o755 });
    try {
      assert.throws(() => findSecrets(work), /gitleaks did not find the planted token/);
    } finally {
      if (real === undefined) delete process.env.GITLEAKS;
      else process.env.GITLEAKS = real;
    }
  });
}

test('the command shows the secrets and fails', () => {
  const folder = path.join(work, 'eng/tests');
  mkdirSync(folder, { recursive: true });
  cpSync(path.join(import.meta.dirname, 'secrets.mjs'), path.join(folder, 'secrets.mjs'));
  cpSync(path.join(import.meta.dirname, '../../.gitleaks.toml'), path.join(work, '.gitleaks.toml'));
  const run = () => spawnSync(process.execPath, [path.join(folder, 'secrets.mjs')], { encoding: 'utf8' });
  const clean = run();
  assert.equal(clean.status, 0, clean.stderr);
  assert.equal(clean.stdout, 'No secret in the files or in the history.\n');
  // git reads "\n" between quotes as a line break.
  commit({ '"a\\nb.txt"': token });
  const leak = run();
  assert.equal(leak.status, 1);
  assert.match(leak.stderr, /^github-pat: object \w+, "a\\nb\.txt"\nSee the commits/);
});
