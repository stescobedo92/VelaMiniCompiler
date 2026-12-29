// The security rules of the GitHub workflows. workflows.test.mjs applies them to .github/workflows and to planted defects.
import { isDeepStrictEqual } from 'node:util';

// Reads the part of YAML that the workflows use, and refuses the rest, so that no line escapes the rules.
export function parse(text) {
  const lines = text.split(/\r?\n/);
  let at = 0;
  const fail = reason => { throw new Error(`Line ${at + 1}: ${reason}: ${lines[at]}`); };
  // Other parsers take some of the refused characters for the end of a line or for a space.
  at = lines.findIndex(line => /[^ -~]/.test(line));
  if (at >= 0) fail('only printable ASCII characters are allowed');
  at = 0;
  const column = line => line.length - line.trimStart().length;
  const next = () => {
    while (at < lines.length && /^\s*(#.*)?$/.test(lines[at])) at++;
    return at < lines.length ? column(lines[at]) : -1;
  };

  function scalar(raw) {
    const quoted = /^(?:'((?:[^']|'')*)'|"([^"\\]*)")(?:\s+#.*)?$/.exec(raw);
    if (quoted) return quoted[1]?.replaceAll("''", "'") ?? quoted[2];
    const plain = raw.replace(/\s+#.*$/, '').trim();
    if (/^\[[^[\]{}'"]*\]$/.test(plain)) return plain.slice(1, -1).split(',').map(item => item.trim()).filter(Boolean);
    if (/^['"[\]{}&*!|>%@`?]/.test(plain) || /:(\s|$)/.test(plain)) fail('this YAML is not supported');
    return plain;
  }

  function value(raw, parent) {
    if (raw === '|' || raw === '|-') {
      const content = [];
      for (; at < lines.length && (lines[at].trim() === '' || column(lines[at]) > parent); at++) content.push(lines[at]);
      const margin = Math.min(...content.filter(line => line.trim()).map(column));
      return `${content.map(line => line.slice(margin)).join('\n').trimEnd()}${raw === '|' ? '\n' : ''}`;
    }
    if (raw !== '' && !raw.startsWith('#')) {
      at--;
      const result = scalar(raw);
      at++;
      return result;
    }
    const inner = next();
    return inner > parent || (inner === parent && lines[at].startsWith('- ', inner)) ? block(inner) : null;
  }

  function block(start) {
    const isList = lines[at].startsWith('- ', start);
    const result = isList ? [] : {};
    while (next() === start) {
      const line = lines[at].slice(start);
      if (line.startsWith('- ') !== isList) break;
      if (isList && /^- [\w.-]+:(\s|$)/.test(line)) {
        lines[at] = `${' '.repeat(start + 2)}${line.slice(2)}`;
        result.push(block(start + 2));
      } else if (isList) {
        const item = scalar(line.slice(2));
        at++;
        result.push(item);
      } else {
        const entry = /^([\w.-]+):(?:\s+(.*))?$/.exec(line);
        if (!entry) fail('this YAML is not supported');
        if (Object.hasOwn(result, entry[1])) fail('a repeated key');
        // Such as "__proto__", which would change the object instead of adding a job to it.
        if (entry[1] in {}) fail('this name is not allowed');
        at++;
        result[entry[1]] = value(entry[2] ?? '', start);
      }
    }
    return result;
  }

  const result = next() === 0 ? block(0) : {};
  // A line that no block takes.
  if (at < lines.length) fail('unexpected indentation');
  return result;
}

const triggers = new Set(['push', 'pull_request', 'schedule', 'workflow_dispatch']);
const build = { contents: 'read', 'id-token': 'write', attestations: 'write' };

// The jobs that may do more than read the source.
const granted = {
  'codeql.yml': {
    analyze: { contents: 'read', 'security-events': 'write' },
    scripts: { contents: 'read', 'security-events': 'write' },
  },
  'docs.yml': { deploy: { pages: 'write', 'id-token': 'write' } },
  'release.yml': { windows: build, macos: build, linux: build, publish: { contents: 'write', attestations: 'read' } },
};

// The jobs with a GitHub environment, which is what gives them secrets.
const environments = {
  'docs.yml': { deploy: 'github-pages' },
  'release.yml': { signing_preflight: 'release', windows: 'release', macos: 'release', linux: 'release', publish: 'release' },
};

// The files that a release workflow uploads for each platform.
const distributions = ['release-linux-x64', 'release-macos-arm64', 'release-macos-x64', 'release-windows-x64'];

// The variables of the workflow and of the job that publishes, and the last two steps of this job, word for word. No later step
// can change the files after their verification or ignore its result. Review the earlier steps of the job, because they could
// change the programs that the verification starts.
const publication = {
  workflow: { DOTNET_NOLOGO: 'true', DOTNET_CLI_TELEMETRY_OPTOUT: 'true', MSBuildEnableWorkloadResolver: 'false' },
  job: {
    VERSION: '${{ needs.prepare.outputs.version }}',
    TAG: '${{ needs.prepare.outputs.tag }}',
    SIGNED: '${{ needs.signing_preflight.outputs.sign }}',
  },
  steps: [
    {
      name: 'Verify the origin and the components of every file',
      shell: 'bash',
      env: { GH_TOKEN: '${{ github.token }}' },
      run: './eng/release/verify-release.sh release "$VERSION" "$GITHUB_SHA"',
    },
    {
      name: 'Create GitHub Release',
      shell: 'bash',
      env: { GH_TOKEN: '${{ github.token }}' },
      run: `gh release create "$TAG" release/* \\
  --verify-tag \\
  --title "Vela $VERSION" \\
  --notes-file "$RUNNER_TEMP/notes.md" \\
  --repo "$GITHUB_REPOSITORY"
`,
    },
  ],
};

// The keys that the rules know. Another one, such as "continue-on-error" or "container", needs a new rule first.
const known = {
  workflow: new Set(['name', 'on', 'permissions', 'concurrency', 'env', 'jobs']),
  job: new Set(['name', 'needs', 'if', 'runs-on', 'environment', 'permissions', 'outputs', 'strategy', 'env', 'timeout-minutes', 'steps']),
  step: new Set(['id', 'name', 'if', 'uses', 'with', 'env', 'shell', 'working-directory', 'run']),
};

const same = (left, right) => JSON.stringify(Object.entries(left).sort()) === JSON.stringify(Object.entries(right).sort());
const uses = (step, action) => step.uses?.toLowerCase().startsWith(`${action}@`) ?? false;

// The text inside each ${{ }} of a value. A string of an expression can contain braces.
function expressions(value) {
  if (typeof value === 'string') return Array.from(value.matchAll(/\$\{\{((?:'[^']*'|[^'])*?)\}\}/g), match => match[1].trim());
  return value === null || typeof value !== 'object' ? [] : Object.values(value).flatMap(expressions);
}

const hasSecret = value => expressions(value).some(expression => /\bsecrets\b/i.test(expression));

// Common tools that download other tools. These need an exact version, and "null" is a tool that has no safe form here: for a
// .NET tool that is .config/dotnet-tools.json. A safe command is the complete line, so that no other command can follow it. The
// packages of Ubuntu have the signature of the distribution.
const tools = [
  [/\b(?:gem|pip[\d.]*|pipx|uv|cargo|brew|winget|snap|rustup)\s.*\b(?:install|i|add|upgrade)\b/i, null],
  [/\b(?:npx|bunx|dnx|uvx|pipx run|dotnet tool exec|dotnet new install|gh extension|gh release download|gh repo clone|corepack|add-apt-repository)\b/i, null],
  [/\bnpm .*\b(?:exec|x|create|init)\b/i, null],
  [/\bnpm .*\b(?:install|i|add)\b/i, /^(?=.* --ignore-scripts )npm install(?: --prefix "[^"(`]*"| -[\w-]+)*(?: (?:@[\w.-]+\/)?[\w.-]+@\d+\.\d+\.\d+)+$/],
  [/\b(?:pnpm|yarn|bun)\s.*\b(?:install|i|add|dlx|x|create)\b/i, null],
  [/\b(?:Install|Save)-(?:Module|Script|PSResource|Package)\b/i, null],
  [/\bgit\s.*\bclone\b/i, null],
  [/\b(?:docker|podman)\s.*\b(?:run|pull|create)\b/i, /^docker run(?: --rm)? [\w./-]+@sha256:[0-9a-f]{64}$/],
  [/\bchoco .*\b(?:install|upgrade)\b/i, /^choco install [\w.-]+ --version=\d+(?:\.\d+)+(?: --[\w-]+)*$/],
  [/\bdotnet tool (?:install|update)\b/i, null],
  [/\bgo (?:install|run)\s.*[a-z]\.[a-z]+\//, /^(?:GOBIN="[^"(`]*" )?go install [\w./-]+@v\d+\.\d+\.\d+$/],
];

// PowerShell asks only "$base", the server that the same script starts on this computer.
const request = /\b(?:irm|Invoke-RestMethod|DownloadString|DownloadFile|Start-BitsTransfer)\b/i;
const toBase = /^(?:\$\w+ = )?Invoke-RestMethod "\$base\/[^"(]*"(?: -\w+ (?:\w+|'[^']*'))*$/;
const localBase = /^\$base = "http:\/\/127\.0\.0\.1:\$\w+"$/;

// Any other download is one file of curl, and the next command compares its checksum. The script must stop at an error, which
// PowerShell does not do for a program.
const download = /\b(?:curl|wget|iwr|Invoke-WebRequest)\b/i;
const toFile = /^curl(?: (?!#|--(?:o|remote|next|config)|-\w*[oOJK])[^\s|`(<>;&]+)* --output ("?)([\w$./-]+)\1(?: (?!#|--(?:o|remote|next|config)|-\w*[oOJK])[^\s|`(<>;&]+)*$/;
const checksum = /^echo "(?:\$\w+|[0-9a-f]{64}) ([\w$./-]+)" \| sha256sum --check(?: --quiet)?(?: #.*)?$/;

export function unsafeInstalls(text, stopsAtErrors) {
  const code = text.split(/\r?\n/).map(line => line.trim()).filter(line => !line.startsWith('#')).join('\n');
  // A command can continue on the next line, after "\" in Bash and after "`" in PowerShell.
  const lines = code.replace(/[\\`]\n/g, ' ').split('\n').map(line => line.replace(/\s+/g, ' ')).filter(line => line !== '');
  const bases = lines.filter(line => /\$base\s*=/i.test(line));
  const isLocal = bases.length > 0 && bases.every(line => localBase.test(line));
  const isChecked = (line, next = '') => {
    const file = toFile.exec(line)?.[2];
    return stopsAtErrors && file !== undefined && file === checksum.exec(next)?.[1];
  };
  return lines.filter((line, index) =>
    (download.test(line) && !isChecked(line, lines[index + 1])) ||
    (request.test(line) && !(isLocal && toBase.test(line))) ||
    tools.some(([tool, safe]) => tool.test(line) && !safe?.test(line)));
}

// Every published file has an attestation of its origin and one of its components, a job without secrets compares it with its
// component list, and nothing changes the files between their verification and the release.
function releaseProblems({ env, jobs }) {
  const problems = [];
  const builds = Object.entries(jobs).filter(([, job]) =>
    job.steps.some(step => uses(step, 'actions/upload-artifact') && step.with.name.startsWith('release-')));
  if (builds.length === 0) problems.push('no job builds a release');
  for (const [name, { steps }] of builds) {
    const last = steps.slice(-4);
    const files = last[3].with?.path;
    if (last.some(step => step.if !== undefined)) problems.push(`${name}: a condition can leave out an attestation`);
    if (!/sbom\.mjs create /.test(last[0]?.run ?? '')) problems.push(`${name}: the component list is not made right before the attestations`);
    if (!uses(last[1], 'actions/attest') || last[1].with['subject-path'] !== files || last[1].with['sbom-path']) {
      problems.push(`${name}: the origin of the uploaded files is not attested`);
    }
    if (!uses(last[2], 'actions/attest') || last[2].with['subject-path'] !== files || !last[2].with['sbom-path']) {
      problems.push(`${name}: the components of the uploaded files are not attested`);
    }
  }
  const { needs, steps } = jobs.publish;
  const comparison = jobs.verify.steps.at(-1);
  if (jobs.verify.strategy.matrix.include.map(item => item.artifact).sort().join() !== distributions.join()) {
    problems.push('verify: it does not check every platform');
  }
  if (comparison.if !== undefined || !/^ *node \.\/eng\/release\/sbom\.mjs check .*\n *if \(\$LASTEXITCODE -ne 0\) \{ throw /m.test(comparison.run)) {
    problems.push('verify: the files are not compared with the component list');
  }
  for (const name of ['prepare', 'signing_preflight', 'verify', ...builds.map(([job]) => job)]) {
    if (!needs.includes(name)) problems.push(`publish: it does not wait for ${name}`);
  }
  // Another condition, such as always(), would publish after a failure.
  if (jobs.publish.if !== "needs.prepare.outputs.publish == 'true'") problems.push('publish: another condition');
  if (!isDeepStrictEqual({ workflow: env, job: jobs.publish.env, steps: steps.slice(-2) }, publication)) {
    problems.push('publish: the variables or the last two steps are not exactly the verification of the files and their release');
  }
  return problems;
}

export function findProblems(file, text) {
  const problems = [];
  const workflow = parse(text);
  const checkKeys = (title, value, kind) => {
    for (const key of Object.keys(value)) if (!known[kind].has(key)) problems.push(`${title}: the rules do not know "${key}"`);
  };
  checkKeys('workflow', workflow, 'workflow');
  const actions = text.split(/\r?\n/).filter(line => /^\s*(?:- )?uses:/.test(line)).map(line => line.trim());
  for (const line of actions) {
    if (!/uses: [\w.-]+\/[\w./-]+@[0-9a-f]{40} # v\d+(\.\d+)*$/.test(line)) problems.push(`action without a commit hash and version: ${line}`);
  }

  const on = typeof workflow.on === 'string' ? [workflow.on] : Array.isArray(workflow.on) ? workflow.on : Object.keys(workflow.on);
  for (const name of on) if (!triggers.has(name)) problems.push(`trigger that is not allowed: ${name}`);
  // Every push to a pull request starts all the checks, so it ends the run of the previous one. Outside of a pull request the
  // group of a run is its own, and the name of the file keeps the groups of two workflows apart. Only the site has one group for all
  // its runs, where a run that waits ends when another one comes.
  const perPullRequest = { group: `${file.replace(/\.yml$/, '')}-\${{ github.event.pull_request.number || github.run_id }}`, 'cancel-in-progress': 'true' };
  const expected = on.includes('pull_request') ? perPullRequest : file === 'docs.yml' ? { group: 'pages', 'cancel-in-progress': 'false' } : {};
  if (!same(workflow.concurrency ?? {}, expected)) {
    problems.push('a new push does not end the run of the previous one in its pull request, or another run ends');
  }
  if (!same(workflow.permissions ?? {}, { contents: 'read' })) problems.push('the permissions of the workflow are not exactly "contents: read"');
  if (hasSecret(workflow.env)) problems.push('a secret in the variables of the workflow');

  let read = 0;
  for (const [name, job] of Object.entries(workflow.jobs)) {
    const permissions = granted[file]?.[name] ?? { contents: 'read' };
    if (job.permissions !== undefined && !same(job.permissions, permissions)) problems.push(`${name}: permissions that are not allowed`);
    if (!Array.isArray(job.steps)) {
      problems.push(`${name}: a job without steps`);
      continue;
    }
    checkKeys(name, job, 'job');
    const { steps, ...settings } = job;
    if (hasSecret(settings)) problems.push(`${name}: a secret outside a step`);
    const environment = job.environment?.name ?? job.environment;
    if (environment !== environments[file]?.[name]) problems.push(`${name}: the environment is not the expected one`);
    if (hasSecret(steps) && !environment) problems.push(`${name}: a secret without an environment`);
    if (expressions(job.strategy).length > 0) problems.push(`${name}: a value of the matrix is not constant`);
    for (const step of steps) {
      const title = `${name}, ${step.name ?? step.uses}`;
      const { env, ...rest } = step;
      if (step.uses) read++;
      checkKeys(title, step, 'step');
      if (hasSecret(rest)) problems.push(`${title}: a secret outside "env"`);
      for (const expression of expressions([step.run, step.shell, step['working-directory'], step.with?.script])) {
        if (!/^matrix\.[\w-]+$/.test(expression)) problems.push(`${title}: the expression ${expression} becomes part of a script`);
      }
      for (const line of unsafeInstalls(step.run ?? '', step.shell === 'bash')) {
        problems.push(`${title}: a tool without an exact version or in a form that the rules do not know, or a download without its checksum in the next line of a Bash script: ${line}`);
      }
      if (uses(step, 'actions/checkout') && step.with?.['persist-credentials'] !== 'false') {
        problems.push(`${title}: the token stays in the git settings`);
      }
    }
  }
  if (read !== actions.length) problems.push('some actions were not read');
  if (file === 'release.yml') problems.push(...releaseProblems(workflow));
  return problems;
}
