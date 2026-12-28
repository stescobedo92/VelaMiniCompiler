import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { chmodSync, mkdirSync, mkdtempSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';

const script = path.join(import.meta.dirname, 'verify-release.sh');
const names = [
  ...['.cdx.json', '.exe', '.msi', '.wixpdb', '.zip', '-setup.exe', '-setup.wixpdb'].map(end => `vela-1.2.3-win-x64${end}`),
  ...['arm64', 'x64'].flatMap(cpu => ['', '.cdx.json', '.dmg', '.pkg', '.tar.gz'].map(end => `vela-1.2.3-macos-${cpu}${end}`)),
  ...['', '.cdx.json', '.tar.gz'].map(end => `vela-1.2.3-linux-x64${end}`),
  'vela-1.2.3-1.x86_64.rpm', 'vela_1.2.3_amd64.deb',
];
const signatures = ['vela-linux-signing-key.asc', 'vela-1.2.3-linux-x64.asc', 'vela-1.2.3-linux-x64.tar.gz.asc', 'vela-1.2.3-1.x86_64.rpm.asc', 'vela_1.2.3_amd64.deb.asc'];

// Takes the place of the GitHub CLI: ATTESTED has a line "predicate digest name" for each attested file. It needs every option.
const gh = `#!/bin/bash
set -o pipefail
options="--repo owner/vela --signer-workflow owner/vela/.github/workflows/release.yml --source-ref refs/tags/v1.2.3"
options+=" --source-digest $COMMIT --deny-self-hosted-runners --predicate-type"
[[ "$1 $2" == 'attestation verify' && "\${*:4:10}" == "$options" ]] || exit 2
digest="$(sha256sum < "$3" | cut -d ' ' -f 1)"
grep "^\${14} $digest " "$ATTESTED" | cut -d ' ' -f 2-
`;

// A git hook sets these variables, and then git uses the repository of the hook.
for (const name of Object.keys(process.env)) if (name.startsWith('GIT_')) delete process.env[name];

let work, commit;

function git(options, input) {
  const result = spawnSync('git', ['-C', work, ...options], { input, encoding: 'utf8' });
  assert.equal(result.status, 0, result.stderr);
  return result.stdout.trim();
}

const file = name => path.join(work, 'release', name);
const digest = content => createHash('sha256').update(content).digest('hex');

const sums = files => writeFileSync(file('SHA256SUMS'), files.map(name => `${digest(name)}  ${name}\n`).join(''));

function attest(files, predicates = ['https://slsa.dev/provenance/v1', 'https://cyclonedx.org/bom']) {
  writeFileSync(path.join(work, 'attested'), predicates.flatMap(predicate => files.map(name => `${predicate} ${digest(name)} ${name}\n`)).join(''));
}

function verify(environment = {}, version = '1.2.3') {
  return spawnSync(script, ['release', version, commit], {
    cwd: work, encoding: 'utf8',
    env: { PATH: `${work}/bin:${process.env.PATH}`, HOME: work, GITHUB_REPOSITORY: 'owner/vela', COMMIT: commit, ATTESTED: `${work}/attested`, ...environment },
  });
}

function refuses(expected, environment) {
  const result = verify(environment);
  assert.equal(result.status, 1, result.stdout);
  assert.match(result.stdout + result.stderr, expected);
}

beforeEach(() => {
  work = mkdtempSync(path.join(tmpdir(), 'vela-release-'));
  git(['init', '--quiet']);
  git(['remote', 'add', 'origin', work]);
  git(['fast-import', '--quiet'], `commit refs/heads/other
mark :1
committer Test <test@example.invalid> 0 +0000
data 0

tag v1.2.3
from :1
tagger Test <test@example.invalid> 0 +0000
data 0

`);
  commit = git(['rev-parse', 'v1.2.3^{commit}']);
  for (const folder of ['bin', 'release']) mkdirSync(path.join(work, folder));
  writeFileSync(path.join(work, 'bin/gh'), gh);
  chmodSync(path.join(work, 'bin/gh'), 0o755);
  for (const name of names) writeFileSync(file(name), name);
  sums(names);
  attest(names);
});
afterEach(() => rmSync(work, { recursive: true, force: true }));

test('accepts the files of a release', () => {
  assert.equal(verify().stdout, 'Verified the origin and the components of 22 files. With signatures of the platforms: false.\n');
});

test('requires the signatures of a signed release', () => {
  refuses(/< vela-linux-signing-key\.asc/, { SIGNED: 'true' });
  for (const name of signatures) writeFileSync(file(name), name);
  sums([...names, ...signatures]);
  refuses(/vela-linux-signing-key\.asc has no valid attestation/);
  attest([...names, ...signatures]);
  assert.match(verify({ SIGNED: 'true' }).stdout, /27 files\. With signatures of the platforms: true/);
});

for (const name of ['-h-vela-1.2.3-win-x64-setup.exe', '--help', '.hidden', 'vela-1.2.3-win-x64.exe.sig', 'folder/']) {
  test(`refuses the extra file ${name}`, () => {
    if (name.endsWith('/')) mkdirSync(file(name));
    else writeFileSync(file(name), names[0]);
    refuses(new RegExp(`> ${name.replace('/', '')}`));
  });
}

test('refuses a missing file', () => {
  rmSync(file(names[3]));
  refuses(/< vela-1\.2\.3-win-x64\.wixpdb/);
});

test('refuses a file with other content', () => {
  writeFileSync(file(names[0]), 'changed');
  refuses(/SHA256SUMS is wrong/);
  writeFileSync(file('SHA256SUMS'), [...names.slice(1).map(name => `${digest(name)}  ${name}\n`), `${digest('changed')}  ${names[0]}\n`].join(''));
  refuses(/win-x64\.cdx\.json has no valid attestation/);
});

test('refuses two files that changed places', () => {
  renameSync(file(names[1]), file('x'));
  renameSync(file(names[2]), file(names[1]));
  renameSync(file('x'), file(names[2]));
  writeFileSync(file('SHA256SUMS'), readFileSync(file('SHA256SUMS'), 'utf8')
    .replace(`${digest(names[1])}  ${names[1]}`, `${digest(names[2])}  ${names[1]}`).replace(`${digest(names[2])}  ${names[2]}`, `${digest(names[1])}  ${names[2]}`));
  refuses(/win-x64\.exe has the content of another file/);
});

for (const [name, predicate] of [['origin', 'https://cyclonedx.org/bom'], ['components', 'https://slsa.dev/provenance/v1']]) {
  test(`refuses files without the attestation of their ${name}`, () => {
    attest(names, [predicate]);
    refuses(name === 'origin' ? /slsa\.dev/ : /cyclonedx\.org/);
  });
}

test('refuses wrong checksums', () => {
  sums(names.slice(1));
  refuses(/SHA256SUMS is wrong/);
  rmSync(file('SHA256SUMS'));
  refuses(/< SHA256SUMS/);
});

test('refuses a tag that moved, a missing tag and wrong arguments', () => {
  git(['fast-import', '--quiet', '--force'], 'commit refs/tags/v1.2.3\ncommitter Test <test@example.invalid> 1 +0000\ndata 1\nx\n');
  refuses(/The tag v1\.2\.3 names '[0-9a-f]{40}' and not/);
  git(['update-ref', 'refs/tags/z/refs/tags/v1.2.3', commit]);
  refuses(/The tag v1\.2\.3 names '[0-9a-f]{40}' and not/);
  git(['tag', '--delete', 'v1.2.3']);
  refuses(/names '' and not/);
  assert.equal(verify({}, '1.2.3-x').status, 64);
});
