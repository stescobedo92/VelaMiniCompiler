// Looks for secrets with gitleaks in every version of every file, and in every commit message, of HEAD and the index. It needs the
// complete history, and gitleaks in PATH or in GITLEAKS.
//
//   node eng/tests/secrets.mjs

import { spawnSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const settings = path.join(import.meta.dirname, '../../.gitleaks.toml');

// gitleaks reads a file in parts of 100,000 characters, and does not find a secret that lies in two of them. It gets shorter
// files instead, and two files that follow each other share more text than a PGP key with several subkeys needs.
const size = 65_000;
const shared = 16_000;

// gitleaks skips a file that starts like an archive or a program. The last sign that it knows is at 32,769 in a long file, and
// at 512 in a shorter one. Empty lines take these places.
const lines = length => Buffer.alloc(length > 32_000 ? 33_000 : 600, '\n');

// The rules of gitleaks 8.30.1 and of .gitleaks.toml that need the name of a file. gitleaks sees no other name, because it skips
// some, such as package-lock.json and *.svg.
const ending = /(?:nuget\.config|\.(?:hcl|jks|p12|pfx|php|pvk|snk|tf|ya?ml))$/i;

function git(repository, options, input) {
  const result = spawnSync('git', ['-C', repository, ...options], { input, maxBuffer: Infinity });
  if (result.error || result.status !== 0) throw new Error(`git ${options[0]}: ${result.error?.message ?? result.stderr}`);
  return result.stdout;
}

const entries = (output, separator) => output.toString().split(separator).filter(Boolean);

// The names of every object: the paths of a version of a file, or the commit.
function listObjects(repository) {
  const objects = new Map();
  const add = (mode, id, name) => {
    // A deleted file and a submodule have no content here.
    if (mode === '000000' || mode === '160000') return;
    if (!objects.has(id)) objects.set(id, new Set());
    objects.get(id).add(name);
  };
  for (const entry of entries(git(repository, ['ls-files', '--stage', '-z']), '\0')) {
    const [mode, id] = entry.split(' ');
    add(mode, id, entry.slice(entry.indexOf('\t') + 1));
  }
  const commits = git(repository, ['rev-list', 'HEAD']);
  for (const id of entries(commits, '\n')) add('commit', id, `commit ${id}`);
  // Pairs of ":old-mode new-mode old-id new-id status" and the path, with the changes of a merge against each parent.
  const changes = entries(git(repository, ['diff-tree', '--stdin', '--root', '-r', '-m', '--raw', '-z', '--no-renames', '--no-commit-id'], commits), '\0');
  for (let at = 0; at < changes.length; at += 2) {
    const [, mode, , id] = changes[at].split(' ');
    add(mode, id, changes[at + 1]);
  }
  return objects;
}

// Yields each object with its content, 500 at a time to keep the memory small.
function* readObjects(repository, objects) {
  const ids = [...objects.keys()];
  for (let first = 0; first < ids.length; first += 500) {
    const group = ids.slice(first, first + 500);
    const output = git(repository, ['cat-file', '--batch'], group.join('\n'));
    let at = 0;
    for (const id of group) {
      const line = output.indexOf('\n', at);
      const length = Number(output.toString('latin1', at, line).split(' ')[2]);
      if (Number.isNaN(length)) throw new Error(`git cannot read the object ${id}.`);
      yield [id, output.subarray(line + 1, line + 1 + length)];
      at = line + length + 2;
    }
  }
}

function* split(content) {
  let texts = [content];
  if (content.includes(0)) {
    // UTF-32 and UTF-16 text is readable without its zeros, and in UTF-16 two more can end a part. In other data one ends a text.
    const text = content.toString('latin1');
    texts = [text.replaceAll('\0', ''), text.replaceAll('\0\0', '\n').replaceAll('\0', ''), text.replaceAll('\0', '\n')]
      .map(variant => Buffer.from(variant, 'latin1'));
  }
  for (const text of texts) {
    let at = 0;
    do {
      const part = text.subarray(at, at + size);
      yield Buffer.concat([lines(part.length), part]);
      at += size - shared;
    } while (at + shared < text.length);
  }
}

// Returns "rule: place" for each secret, and never the secret. A line break in a name could give a command to GitHub.
export function findSecrets(repository) {
  if (entries(git(repository, ['rev-parse', '--is-shallow-repository']), '\n')[0] !== 'false') {
    throw new Error('The history is not complete. Run: git fetch --unshallow');
  }
  const work = mkdtempSync(path.join(tmpdir(), 'vela-secrets-'));
  try {
    const files = path.join(work, 'files');
    mkdirSync(files);
    const places = [];
    const add = (place, content, end = '') => {
      for (const part of split(content)) writeFileSync(path.join(files, `${places.push(place) - 1}${end}`), part);
    };
    const objects = listObjects(repository);
    for (const [id, content] of readObjects(repository, objects)) {
      for (const end of new Set([...objects.get(id)].map(name => ending.exec(name)?.[0]))) add(id, content, end);
    }
    add('names', Buffer.from([...objects.values()].flatMap(names => [...names]).join('\n')));
    // A new value in the format of a GitHub token proves in every run that gitleaks works.
    add('planted', Buffer.from(`ghp_${randomBytes(18).toString('hex')}`));

    const report = path.join(work, 'report.json');
    // Comments such as "gitleaks:allow" and a file .gitleaksignore are no exceptions, so .gitleaks.toml has all of them.
    const result = spawnSync(process.env.GITLEAKS ?? 'gitleaks', ['dir', files, '--config', settings, '--ignore-gitleaks-allow', '--redact=100',
      '--exit-code', '3', '--no-banner', '--log-level', 'error', '--report-format', 'json', '--report-path', report], { cwd: files, encoding: 'utf8' });
    if (result.error || result.status !== 3) {
      throw new Error(`gitleaks did not find the planted token: ${result.error?.message ?? `exit code ${result.status} ${result.stderr}`}`);
    }
    const found = JSON.parse(readFileSync(report, 'utf8')).map(({ RuleID, File }) => [RuleID, places[Number.parseInt(path.basename(File), 10)]]);
    if (!found.some(([, place]) => place === 'planted')) throw new Error('gitleaks did not find the planted token.');
    const secretName = found.some(([, place]) => place === 'names');
    return [...new Set(found.filter(([, place]) => place !== 'planted').map(([rule, place]) => {
      if (place === 'names') return `${rule}: the name of a file`;
      return `${rule}: object ${place}${secretName ? '' : `, ${[...objects.get(place)].map(name => JSON.stringify(name)).join(', ')}`}`;
    }))].sort();
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
}

if (process.argv[1] && realpathSync(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const secrets = findSecrets(path.join(import.meta.dirname, '../..'));
  for (const secret of secrets) console.error(secret);
  if (secrets.length > 0) {
    console.error('See the commits of an object with: git log --find-object=ID');
    process.exitCode = 1;
  } else {
    console.log('No secret in the files or in the history.');
  }
}
