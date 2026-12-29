import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { findProblems, parse, unsafeInstalls } from './workflows.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const folder = path.join(root, '.github/workflows');
const read = file => readFileSync(path.join(folder, file), 'utf8');
const release = read('release.yml');
const script = (job, name) => parse(release).jobs[job].steps.find(step => step.name === name).run;
// A git hook sets these variables, and then git uses the repository of the hook.
for (const name of Object.keys(process.env)) if (name.startsWith('GIT_')) delete process.env[name];

let work;

beforeEach(() => { work = mkdtempSync(path.join(tmpdir(), 'vela-workflows-')); });
afterEach(() => rmSync(work, { recursive: true, force: true }));

// Runs a script with the options that GitHub uses for "shell: bash".
function bash(run, environment, cwd = work) {
  return spawnSync('bash', ['--noprofile', '--norc', '-eo', 'pipefail', '-c', run], {
    cwd, encoding: 'utf8', env: { PATH: process.env.PATH, HOME: work, ...environment },
  });
}

for (const file of readdirSync(folder)) {
  test(`${file} follows the rules`, () => {
    assert.match(file, /\.yml$/);
    assert.deepEqual(findProblems(file, read(file)), []);
  });
}

test('the scripts of the repository install tools with an exact version', () => {
  const files = readdirSync(path.join(root, 'eng'), { recursive: true, withFileTypes: true })
    .filter(entry => entry.isFile() && /\.(sh|ps1)$/.test(entry.name));
  assert.ok(files.length > 10);
  for (const file of files) {
    const text = readFileSync(path.join(file.parentPath, file.name), 'utf8');
    assert.deepEqual(unsafeInstalls(text, /^#!.*\bbash\n[^]*^set -e/m.test(text)), [], file.name);
  }
});

const good = `name: Good
on:
  pull_request:

permissions:
  contents: read

concurrency:
  group: docs-\${{ github.event.pull_request.number || github.run_id }}
  cancel-in-progress: true

jobs:
  deploy:
    runs-on: ubuntu-24.04
    environment: github-pages
    steps:
      - name: Check out source
        uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7
        with:
          persist-credentials: false

      - name: Test
        env:
          TITLE: \${{ github.event.pull_request.title }}
          KEY: \${{ secrets.KEY }}
        run: echo "$TITLE"
`;

test('a workflow without defects has no problems', () => {
  assert.deepEqual(findProblems('docs.yml', good), []);
  assert.deepEqual(findProblems('docs.yml', good.replaceAll('\n', '\r\n')), []);
});

const settings = '    environment: github-pages\n';
const command = 'run: echo "$TITLE"';
const title = '${{ github.event.pull_request.title }}';
for (const [name, from, to, expected] of [
  ['an action by tag', /@3d3c\w+ # v7/, '@v7', /without a commit hash/],
  ['an action by hash without its version', ' # v7', '', /without a commit hash/],
  ['an action by tag in a step without a name', '    steps:\n', '    steps:\n      - uses: actions/cache@v4\n', /without a commit hash/],
  ['a trigger with a write token for strangers', 'pull_request:', 'pull_request_target:', /trigger that is not allowed/],
  ['a trigger in a list', 'on:\n  pull_request:', 'on: [push, issue_comment]', /not allowed: issue_comment/],
  ['no permissions', 'permissions:\n  contents: read\n', '', /permissions of the workflow/],
  ['write permissions of the workflow', 'contents: read', 'contents: write', /permissions of the workflow/],
  ['no group for the runs of a pull request', /concurrency:\n.*\n.*\n/, '', /does not end the run/],
  ['a push that waits for the previous run', 'cancel-in-progress: true', 'cancel-in-progress: false', /does not end the run/],
  ['a push to master that ends the previous run', 'github.run_id', 'github.ref', /another run ends/],
  ['a group of another workflow', 'group: docs-', 'group: ci-', /another run ends/],
  ['a deployment that ends another one', 'on:\n  pull_request:', 'on: [push]', /another run ends/],
  ['one group for all the runs', /on:[^]*cancel-in-progress: true/, 'on: [push]\n\npermissions:\n  contents: read\n\nconcurrency:\n  group: ci\n  cancel-in-progress: false', /another run ends/],
  ['write permissions of a job', settings, `${settings}    permissions:\n      id-token: write\n`, /permissions that are not allowed/],
  ['a permission shorthand of a job', settings, `${settings}    permissions: write-all\n`, /permissions that are not allowed/],
  ['a secret for the complete workflow', 'jobs:\n', 'env:\n  KEY: ${{ secrets.KEY }}\n\njobs:\n', /a secret in the variables of the workflow/],
  ['a secret for a complete job', settings, `${settings}    env:\n      KEY: \${{ secrets.KEY }}\n`, /a secret outside a step/],
  ['a secret after a brace in a string', settings, `${settings}    env:\n      KEY: \${{ format('Bearer {0}', SECRETS.KEY) }}\n`, /a secret outside a step/],
  ['a secret in a script', 'echo "$TITLE"', 'echo "${{ secrets.KEY }}"', /a secret outside "env"/],
  ['all secrets', '${{ secrets.KEY }}', '${{ toJSON(secrets) }}', null],
  ['a secret without an environment', settings, '', /a secret without an environment/],
  ['a job without its environment', settings, '', /the environment is not the expected one/],
  ['another environment', settings, '    environment: release\n', /the environment is not the expected one/],
  ['text of a stranger in a script', command, `run: echo "${title}"`, /becomes part of a script/],
  ['text of a stranger in a shell', command, `${command}\n        shell: ${title}`, /becomes part of a script/],
  ['text of a stranger in the folder of a script', command, `${command}\n        working-directory: ${title}`, /becomes part of a script/],
  ['text of a stranger in the script of an action', 'persist-credentials: false\n', `persist-credentials: false\n          script: ${title}\n`, /becomes part of a script/],
  ['an action that no step uses', command, `run: |\n          uses: actions/checkout@${'a'.repeat(40)} # v7`, /some actions were not read/],
  ['an expression on two lines in a script', command, 'run: |\n          echo "${{ github.event\n          .pull_request.title }}"', /becomes part of a script/],
  ['text of a stranger in the matrix', settings, `${settings}    strategy:\n      matrix:\n        include:\n          - title: \${{ github.head_ref }}\n`, /not constant/],
  ['a step that may fail', '        run: echo', '        continue-on-error: true\n        run: echo', /do not know "continue-on-error"/],
  ['a container', settings, `${settings}    container: other/image\n`, /do not know "container"/],
  ['another shell for all scripts', 'jobs:\n', 'defaults:\n  run:\n    shell: other {0}\n\njobs:\n', /do not know "defaults"/],
  ['a checkout with capitals that keeps the token', 'actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7\n        with:\n          persist-credentials: false\n', 'Actions/Checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7\n', /the token stays/],
  ['a token in the git settings', '        with:\n          persist-credentials: false\n', '', /the token stays/],
  ['a gem without a version', 'echo "$TITLE"', 'sudo gem install fpm --no-document', /without an exact version/],
  ['a checksum that does not stop the script', command, `run: |\n          curl --output x https://example.org/x\n          echo "$hash  x" | sha256sum --check\n        shell: pwsh`, /without its checksum/],
  ['nothing in a download with its checksum', command, `run: |\n          curl --output x https://example.org/x\n          echo "$hash  x" | sha256sum --check\n        shell: bash`, null],
  ['a reusable workflow', /    steps:[^]*/, '    uses: other/repository/.github/workflows/a.yml@main\n', /a job without steps/],
]) {
  test(`finds ${name}`, () => {
    const text = good.replace(from, () => to);
    assert.notEqual(text, good);
    const problems = findProblems('docs.yml', text);
    if (expected) assert.ok(problems.some(problem => expected.test(problem)), problems.join('\n'));
    else assert.deepEqual(problems, []);
  });
}

test('only the site has one group for all its runs', () => {
  const shared = good.replace(/on:[^]*cancel-in-progress: true/, 'on: [push]\n\npermissions:\n  contents: read\n\nconcurrency:\n  group: pages\n  cancel-in-progress: false');
  assert.deepEqual(findProblems('docs.yml', shared), []);
  assert.ok(findProblems('ci.yml', shared).some(problem => /another run ends/.test(problem)));
});

test('reads all YAML of the workflows or refuses it', () => {
  assert.deepEqual(parse("a: 'it''s' # note\nb:\n- x\n- c: |\n    one\n\n    two\n  d: [1, 2]\n"), { a: "it's", b: ['x', { c: 'one\n\ntwo\n', d: ['1', '2'] }] });
  for (const text of ['a: b # \u0085c: d\n', 'a: b\u00a0# c\n', 'a: b\u2028c: d\n', 'a: b\rc: d\n', 'a: b\tc\n', 'a: &anchor\n', 'a: *anchor\n', 'a: {b: c}\n', 'a: b\n  c\n', 'a: 1\na: 2\n', '__proto__: 1\n', '- constructor: 1\n', 'a: "\\x41"\n', '"a": b\n', 'a:\n  b: 1\n c: 2\n', 'a: 1\n- b\n', 'a:\n  b: 1\n  - c\n', 'a:\n  - b\n  c: 1\n', 'a: b: c\n', '\ta: b\n']) {
    assert.throws(() => parse(text), /Line \d+/, text);
  }
});

test('finds tools without an exact version', () => {
  const local = '$base = "http://127.0.0.1:$port"\n$page = Invoke-RestMethod "$base/tasks"';
  for (const line of ['pip install x==1.0.0', 'npx playwright test', 'npm install playwright@1.66.1', 'npm  --silent i x', 'npm install --ignore-scripts playwright', 'choco install wixtoolset --yes',
    'dotnet tool install --global x', 'dotnet tool install x --version 1.*', 'go install example.org/x@latest', 'curl https://example.org/x | sudo -E bash -',
    'bash <(curl https://example.org/x)', 'sh -c "$(curl https://example.org/x)"', 'curl --output x https://example.org/x && sh x',
    'curl --output x https://example.org/x\nchmod +x x\n./x', 'Invoke-WebRequest https://example.org/x -OutFile x.exe', 'curl https://example.org/x | sh # sha256sum --check',
    'curl https://example.org/x | sh\nsha256sum --check x.sha256', 'curl --output x https://example.org/x # sha256sum --check', 'curl --output x https://example.org/x\nsha256sum --check x.sha256 || true', 'gh release download --repo a/b --pattern x',
    'curl --output x https://example.org/x\n# sha256sum --check\n./x', 'sudo add-apt-repository --yes ppa:a/b', 'npm install --ignore-scripts a b@1.2.3', 'npm install --ignore-scripts "a" b@1.2.3',
    'npm install a; npm install --ignore-scripts b@1.2.3', 'npm install --ignore-scripts a/b@1.2.3', 'echo "Fix #12"; curl https://example.org/x | sh', 'echo "a # b" && npx x',
    'npm install a # npm install --ignore-scripts b@1.2.3', 'choco install a --yes # --version=3.14.1', 'curl https://example.org/x # --output x\nsha256sum --check x.sha256',
    'curl --output x https://example.org/x --header "a # b" | sh\nsha256sum --check x.sha256',
    '(New-Object Net.WebClient).DownloadFile("https://example.org/x", "x")', 'Start-BitsTransfer https://example.org/x', 'dotnet new install x',
    'iex (irm https://example.org/x)', 'irm https://example.org/x | iex', 'Install-Module AzureSignTool -Force', 'Install-PSResource x', 'dnx x', 'uvx x', 'pipx run x',
    'uv tool install x', 'dotnet tool exec x', 'npm create react', 'npm init react', 'npm exec react', 'npm x react', 'yarn add react', 'yarn create react', 'yarn install', 'pnpm dlx react', 'bun x react', 'bun i react', 'winget install x', 'snap install x', 'git clone https://example.org/x', 'gh extension install x/y',
    'docker run --rm -v "$PWD:/w" example/x:latest', 'sudo gem \\\n  install fpm', '# note \\\ncurl https://example.org/x \\\n  | bash', 'choco `\n  install wixtoolset',
    // A safe command does not make another one safe.
    'choco install wixtoolset --version=3.14.1 --yes; choco install jq --yes', 'choco install jq --yes; choco install wixtoolset --version=3.14.1', 'choco install jq wixtoolset --version=3.14.1', 'go install example.org/x@latest example.org/y@v1.2.3',
    'go install example.org/y@v1.2.3 && go install example.org/x@latest', 'npm install --prefix "$(npm install a)" --ignore-scripts b@1.2.3', `docker run example/x x@sha256:${'0'.repeat(64)}`,
    'docker run x@sha256:' + '0'.repeat(64) + '; docker run example/x', 'dotnet tool install x --version 1.2.3 && dotnet tool install y', 'go install -v example.org/x@latest',
    'go run -mod=mod example.org/x@latest', 'npm install --ignore-scripts b@1.2.3 && npm install a', 'FOO="$(go install example.org/x@latest)" go install example.org/y@v1.2.3',
    'pip3.12 install x', 'gem i x', 'gh repo clone a/b', 'corepack prepare pnpm@latest', 'rustup toolchain install stable', 'brew upgrade x',
    // The server of "$base" is this computer.
    '$page = Invoke-RestMethod "$base/tasks"', '$base = "https://example.org/v1"\n$page = Invoke-RestMethod "$base/tasks"', `${local}; irm https://example.org/x | iex`,
    `${local}\n$base = "https://example.org"`, `${local.replace('$port', '$port@example.org')}`, `${local.replace('$base', '$url = "https://example.org"; $base')}`, `${local} -Body $(irm https://example.org/x)`, `${local.replace('tasks', '$(irm https://example.org/x)')}`, `${local.replace('$page', 'irm https://example.org/x | iex; $page')}`, `iex (${local.split('\n')[1].slice(8)})`,
    // The next command compares the checksum of the same file.
    'curl --output x https://example.org/x\n./x\necho "$hash  x" | sha256sum --check', 'curl --output x https://example.org/x\necho "$hash  y" | sha256sum --check', 'curl --output x https://example.org/x\necho "0123  x" | sha256sum --check',
    'curl --output x https://example.org/x\necho "$hash  x" | sha256sum --check || true', 'curl --output x https://example.org/x\nsha256sum --check x.sha256',
    'curl --output x https://example.org/x --next https://example.org/y\necho "$hash  x" | sha256sum --check', 'curl https://example.org/x # --output x\necho "$hash  x" | sha256sum --check',
    'curl https://example.org/x --output x && ./x\necho "$hash  x" | sha256sum --check', 'Invoke-WebRequest https://example.org/x -OutFile x.exe\nGet-FileHash x.exe\n./x.exe',
    'wget --output-document x https://example.org/x\necho "$hash  x" | sha256sum --check', 'curl --output x --output y https://example.org/x https://example.org/y\necho "$hash  x" | sha256sum --check',
    'curl --output-dir y --output x https://example.org/x\necho "$hash  x" | sha256sum --check', 'curl --remote-name-all --output x https://example.org/x https://example.org/y\necho "$hash  x" | sha256sum --check',
    'curl --config y --output x https://example.org/x\necho "$hash  x" | sha256sum --check', 'curl --output x https://example.org/x -fsSLO https://example.org/y\necho "$hash  x" | sha256sum --check',
    'sh y; curl --output x https://example.org/x\necho "$hash  x" | sha256sum --check', 'curl --output x https://example.org/x\ntrue || echo "$hash  x" | sha256sum --check']) {
    assert.equal(unsafeInstalls(line, true).length, 1, line);
  }
  assert.equal(unsafeInstalls('curl -o a https://example.org/a\ncurl -o b https://example.org/b\nsha256sum --check a.sha256', true).length, 2);
  // PowerShell goes on after a program that fails.
  assert.equal(unsafeInstalls('curl --output x https://example.org/x\necho "$hash  x" | sha256sum --check', false).length, 1);
  for (const line of ['npm ci', 'npm install --ignore-scripts playwright@1.66.1', 'choco install wixtoolset --version=3.14.1 --yes', '# pip install x', 'dotnet tool restore',
    'curl --output x https://example.org/x\n\necho "$hash  x" | sha256sum --check --quiet',
    'curl --fail --output "$file" "$url"\necho "$sha256  $file" | sha256sum --check # the published hash', 'npm run docs:build',
    `curl --output x https://example.org/x\necho "${'0'.repeat(64)}  x" | sha256sum --check`,
    'npm install --prefix "$out/tools" -g --ignore-scripts chart.js@4.4.0 @a/b.c@1.2.3', `docker run example/x@sha256:${'0'.repeat(64)}`, local]) {
    assert.deepEqual(unsafeInstalls(line, true), []);
  }
});

const publication = /publish: the variables or the last two steps are not exactly/;
const verification = '      - name: Verify the origin and the components of every file\n';
const creation = '      - name: Create GitHub Release\n';
const comparison = '      - name: Compare the files with the component list, then build and run programs\n';
const attestation = /      - name: Attest the origin[^]*?\n\n/;
for (const [name, from, to, expected] of [
  ['a platform without the origin of its files', attestation, '', /windows: the origin of the uploaded files is not attested/],
  ['a platform that attests only one file', 'subject-path: .release/dist/*', 'subject-path: .release/dist/vela', /macos: the origin of the uploaded files is not attested/],
  ['a platform that attests its components as its origin', '          subject-path: .release/dist/*\n', '          subject-path: .release/dist/*\n          sbom-path: a.json\n', /macos: the origin of the uploaded files is not attested/],
  ['a platform that lists the components of one file', 'subject-path: .release/dist/*\n          sbom-path', 'subject-path: .release/dist/vela\n          sbom-path', /macos: the components of the uploaded files are not attested/],
  ['a platform that lists its components with another action', /(name: Attest the components of every file\n        uses: actions\/)attest@/, '$1cache@', /windows: the components of the uploaded files are not attested/],
  ['a platform without a component list', /          sbom-path: .*linux.*\n/, '', /linux: the components of the uploaded files are not attested/],
  ['a change after the component list', '      - name: Attest the origin', '      - name: Change\n        run: touch .release/dist/x\n\n      - name: Attest the origin', /windows: the component list is not made right before/],
  ['a condition for an attestation', '      - name: Attest the origin of every file\n', '      - name: Attest the origin of every file\n        if: false\n', /windows: a condition can leave out an attestation/],
  ['no platform', /name: release-/g, 'name: files-', /no job builds a release/],
  ['a release that is not verified', 'run: ./eng/release/verify-release.sh', 'run: echo', publication],
  ['a release that ignores the verification', '"$VERSION" "$GITHUB_SHA"', '"$VERSION" "$GITHUB_SHA" || true', publication],
  ['a shell that ignores the verification', `${verification}        shell: bash\n`, `${verification}        shell: bash {0} || true\n`, publication],
  ['another repository for the verification', 'env:\n      VERSION: ${{ needs.prepare.outputs.version }}\n      TAG', 'env:\n      GITHUB_REPOSITORY: other/vela\n      VERSION: ${{ needs.prepare.outputs.version }}\n      TAG', publication],
  ['a script that runs before every step', '\nenv:\n', '\nenv:\n  BASH_ENV: eng/start.sh\n', publication],
  ['a condition for the verification', verification, `${verification}        if: false\n`, publication],
  ['a release before the verification', new RegExp(`(${verification}[^]*?\\n\\n)([^]*?\\n\\n)(?=  linux:)`), '$2$1', publication],
  ['a file that is added after the verification', creation, `      - name: Add\n        run: cp eng/install-local.sh release/vela-install.sh\n\n${creation}`, publication],
  ['a file that is copied with the release', '          gh release create', '          cp eng/install-local.sh "release/vela-install.sh"\n          gh release create', publication],
  ['a file in the command of the release', 'release/* \\\n', 'release/* \\\n            eng/install-local.sh \\\n', publication],
  ['a file that is added to the release', '            --repo "$GITHUB_REPOSITORY"\n\n', '            --repo "$GITHUB_REPOSITORY"\n          gh release upload "$TAG" eng/install-local.sh\n\n', publication],
  ['a step after the release', '\n  linux:\n', '\n      - name: Add\n        run: ./add.sh\n\n  linux:\n', publication],
  ['a release after a failed verification', creation, `${creation}        if: always()\n`, publication],
  ['a comparison that is left out', comparison, `${comparison}        if: false\n`, /verify: the files are not compared/],
  ['a comparison without a result', /\$pin\.DirectoryName \$options\n.*\n/, '$pin.DirectoryName $options\n', /verify: the files are not compared/],
  ['a platform that is not compared', '          - runner: macos-15\n            artifact: release-macos-arm64\n', '', /verify: it does not check every platform/],
  ['the signing keys in the job that runs the programs', '    name: Check ${{ matrix.artifact }}\n', '    name: Check ${{ matrix.artifact }}\n    environment: release\n', /verify: the environment is not the expected one/],
  ['a release without its environment', /(name: Publish GitHub Release[^]*?)    environment: release\n/, '$1', /publish: the environment is not the expected one/],
  ['a release after a failure', "if: needs.prepare.outputs.publish == 'true'", 'if: always()', /publish: another condition/],
  ['a release that does not know if it is signed', /(name: Publish GitHub Release\n    needs:\n      - prepare\n)      - signing_preflight\n/, '$1', /does not wait for signing_preflight/],
  ['a release that does not wait for a platform', '      - linux\n      - verify\n    if:', '      - verify\n    if:', /does not wait for linux/],
  ['a release that does not wait for the comparison', '      - verify\n    if:', '    if:', /does not wait for verify/],
  ['a release that does not wait for the checks of the version', /(name: Publish GitHub Release\n    needs:\n)      - prepare\n/, '$1', /does not wait for prepare/],
]) {
  test(`finds ${name} in the release`, () => {
    const text = release.replace(from, typeof from === 'string' ? () => to : to);
    assert.notEqual(text, release);
    const problems = findProblems('release.yml', text);
    assert.ok(problems.some(problem => expected.test(problem)), problems.join('\n'));
  });
}

// A repository with two commits on master and one on another branch.
function repository(head) {
  const commit = (branch, number, from) => `commit refs/${branch}
mark :${number}
committer Test <test@example.invalid> ${number} +0000
data 1
${number}
${from}M 100644 inline VERSION
data 6
1.2.3
`;
  const input = `${commit('remotes/origin/master', 1, '')}
${commit('remotes/origin/master', 2, 'from :1\n')}
${commit('heads/other', 3, 'from :1\n')}
reset refs/tags/first
from :1

`;
  const cwd = path.join(work, 'repository');
  for (const [options, text] of [[['init', '--quiet', cwd]], [['-C', cwd, 'fast-import', '--quiet'], input], [['-C', cwd, 'checkout', '--quiet', '--detach', head]]]) {
    const result = spawnSync('git', options, { input: text, encoding: 'utf8' });
    assert.equal(result.status, 0, result.stderr);
  }
  return cwd;
}

const push = tag => ({ EVENT_NAME: 'push', REF_NAME: tag, GITHUB_REF: `refs/tags/${tag}` });
const manual = (ref, version, sign, publish) =>
  ({ EVENT_NAME: 'workflow_dispatch', REF_NAME: path.basename(ref), GITHUB_REF: ref, INPUT_VERSION: version, INPUT_SIGN: sign, INPUT_PUBLISH: publish });

for (const [name, head, environment, expected] of [
  ['the tag of the newest commit of master', 'origin/master', push('v1.2.3'), 'version=1.2.3\ntag=v1.2.3\nsign=true\npublish=true\n'],
  ['the tag of an older commit of master', 'first', push('v1.2.3'), 'version=1.2.3\ntag=v1.2.3\nsign=true\npublish=true\n'],
  ['a manual release from its tag', 'origin/master', manual('refs/tags/v1.2.3', '', 'true', 'true'), 'version=1.2.3\ntag=v1.2.3\nsign=true\npublish=true\n'],
  ['a manual test build of a branch', 'other', manual('refs/heads/other', '3.0.0', 'false', 'false'), 'version=3.0.0\ntag=v3.0.0\nsign=false\npublish=false\n'],
  ['a tag outside master', 'other', push('v1.2.3'), /does not name a commit of master/],
  ['a tag of another version', 'origin/master', push('v1.2.4'), /does not match VERSION/],
  ['a tag that is not a version', 'origin/master', push('v1.2'), /must use X\.Y\.Z format/],
  ['a manual release from a branch', 'origin/master', manual('refs/heads/master', '1.2.3', 'true', 'true'), /Publish version 1\.2\.3 from its tag/],
  ['a manual release of another version', 'origin/master', manual('refs/tags/v1.2.3', '1.2.4', 'true', 'true'), /does not match VERSION/],
  ['a manual release without signatures', 'origin/master', manual('refs/tags/v1.2.3', '1.2.3', 'false', 'true'), /unsigned release/],
  ['a version with a second output', 'origin/master', manual('refs/heads/master', '1.2.3\npublish=true', 'false', 'false'), /must use X\.Y\.Z format/],
]) {
  test(`${typeof expected === 'string' ? 'accepts' : 'refuses'} ${name}`, () => {
    const output = path.join(work, 'output');
    writeFileSync(output, '');
    const result = bash(script('prepare', 'Validate version and release mode'), { ...environment, GITHUB_OUTPUT: output }, repository(head));
    if (typeof expected === 'string') {
      assert.equal(result.status, 0, result.stderr);
      assert.equal(readFileSync(output, 'utf8'), expected);
    } else {
      assert.equal(result.status, 1);
      assert.match(result.stderr, expected);
      assert.equal(readFileSync(output, 'utf8'), '');
    }
  });
}
