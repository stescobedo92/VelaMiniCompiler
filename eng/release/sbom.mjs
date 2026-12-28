// The component inventory (SBOM) of a release, in CycloneDX 1.6 JSON. It needs only Node.js.
//
//   node eng/release/sbom.mjs create VERSION RUNTIME PUBLISH_DIRECTORY OUTPUT_FILE
//   node eng/release/sbom.mjs check SBOM_FILE INSTALL_DIRECTORY [--complete]
//
// `create` lists every file of the staged compiler with its SHA-256, the NuGet packages inside the native programs, and
// the packages that `vela build` can download later. Run it after the last change to the files, which is the signature.
// `check` fails when an installation has a file that the inventory does not list or that has other content. With
// `--complete`, it also fails when a listed file is missing; the installers leave out the debug symbols.
import { execFileSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { existsSync, readdirSync, readFileSync, realpathSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repository = path.resolve(import.meta.dirname, '../..');
const programs = ['Vela.Cli', 'Vela.LanguageServer', 'Vela.DebugAdapter'];
const root = 'vela';

// Packages that take part in the build and leave no code in the programs.
const buildTools = /^(Microsoft\.DotNet\.ILCompiler|Microsoft\.NET\.ILLink\.Tasks|runtime\..+\.Microsoft\.DotNet\.ILCompiler)$/;
const nativeRuntime = /^Microsoft\.NETCore\.App\.Runtime\.NativeAOT\./;

/** Lists the files under a folder as sorted relative paths with '/', and rejects links, which could hide content. */
export function listFiles(folder) {
  const files = readdirSync(folder, { recursive: true, withFileTypes: true })
    .filter(entry => !entry.isDirectory())
    .map(entry => {
      const file = path.relative(folder, path.join(entry.parentPath, entry.name)).split(path.sep).join('/');
      if (!entry.isFile()) throw new Error(`'${file}' is not a regular file.`);
      return file;
    });
  return files.sort();
}

function sha256(file) {
  return createHash('sha256').update(readFileSync(file)).digest('hex');
}

/** Reads the resolved packages of one project from the file that the restore writes. */
export function readPackages(assetsFile, runtime) {
  const assets = JSON.parse(readFileSync(assetsFile, 'utf8'));
  const name = Object.keys(assets.targets).find(target => (runtime ? target.endsWith(`/${runtime}`) : !target.includes('/')));
  if (!name) throw new Error(`'${assetsFile}' has no target for ${runtime ?? 'any runtime'}. Publish or restore the project first.`);

  const target = assets.targets[name];
  const versions = new Map(Object.keys(target).map(key => key.split('/')));
  const packages = Object.entries(target)
    .filter(([, library]) => library.type === 'package')
    .map(([key, library]) => {
      const [id, version] = key.split('/');
      const dependencies = Object.keys(library.dependencies ?? {})
        .filter(dependency => versions.has(dependency))
        .map(dependency => reference(dependency, versions.get(dependency)));
      return { id, version, dependencies };
    });

  // The SDK downloads the native runtime, which every program contains, without making it a dependency of the project.
  if (runtime) {
    const framework = Object.values(assets.project.frameworks)[0];
    const downloads = (framework.downloadDependencies ?? [])
      .filter(({ name: id }) => nativeRuntime.test(id) || buildTools.test(id))
      .map(({ name: id, version }) => ({ id, version: version.match(/^\[([^,\]]+)/)[1], dependencies: [] }));
    if (!downloads.some(({ id }) => nativeRuntime.test(id))) throw new Error(`'${assetsFile}' does not name the native runtime.`);
    packages.push(...downloads);
  }

  const folders = Object.keys(assets.packageFolders);
  return packages.map(entry => ({ ...entry, ...describe(folders, entry) }));
}

/** Finds the SHA-512 and the licence of a package in the NuGet cache. */
function describe(folders, { id, version }) {
  const [name, folderVersion] = [id.toLowerCase(), version.toLowerCase()];
  const folder = folders.map(cache => path.join(cache, name, folderVersion)).find(existsSync);
  if (!folder) throw new Error(`The package ${id} ${version} is not in the NuGet cache.`);
  const hash = readFileSync(path.join(folder, `${name}.${folderVersion}.nupkg.sha512`), 'utf8').trim();
  const licence = readFileSync(path.join(folder, `${name}.nuspec`), 'utf8').match(/<license type="expression">([^<]+)<\/license>/);
  return { sha512: Buffer.from(hash, 'base64').toString('hex'), licence: licence?.[1] };
}

function reference(id, version) {
  return `pkg:nuget/${encodeURIComponent(id)}@${encodeURIComponent(version)}`;
}

/** Builds the document from the files of the installation and the packages of each project. */
export function createSbom({ version, runtime, files, included, optional }) {
  const components = new Map();
  const dependencies = new Map([[root, new Set()]]);
  for (const [packages, scope] of [[included, 'required'], [optional, 'optional']]) {
    for (const { id, version: packageVersion, dependencies: names, sha512, licence } of packages) {
      const key = reference(id, packageVersion);
      dependencies.get(root).add(key);
      if (components.has(key)) continue;
      components.set(key, {
        type: nativeRuntime.test(id) ? 'framework' : 'library',
        'bom-ref': key,
        name: id,
        version: packageVersion,
        scope: buildTools.test(id) ? 'excluded' : scope,
        hashes: [{ alg: 'SHA-512', content: sha512 }],
        ...(licence && { licenses: [{ expression: licence }] }),
        purl: key,
      });
      dependencies.set(key, new Set(names));
    }
  }

  const bySortedKey = map => [...map].sort(([a], [b]) => (a < b ? -1 : 1));
  return {
    $schema: 'http://cyclonedx.org/schema/bom-1.6.schema.json',
    bomFormat: 'CycloneDX',
    specVersion: '1.6',
    serialNumber: `urn:uuid:${randomUUID()}`,
    version: 1,
    metadata: {
      timestamp: new Date().toISOString(),
      component: {
        type: 'application',
        'bom-ref': root,
        name: 'vela',
        version,
        licenses: [{ expression: 'Apache-2.0' }],
        purl: `pkg:github/stescobedo92/velaminicompiler@v${version}`,
        properties: [{ name: 'vela:runtime', value: runtime }],
      },
    },
    components: [
      ...bySortedKey(components).map(([, component]) => component),
      ...files.map(({ name, sha256: content }) => ({
        type: 'file',
        'bom-ref': `file:${name}`,
        name,
        hashes: [{ alg: 'SHA-256', content }],
      })),
    ],
    dependencies: bySortedKey(dependencies).map(([ref, dependsOn]) => ({ ref, dependsOn: [...dependsOn].sort() })),
  };
}

/** Compares an installation with its inventory and returns one line for each difference. */
export function compare(sbom, folder, complete) {
  const listed = new Map(sbom.components
    .filter(({ type }) => type === 'file')
    .map(({ name, hashes }) => [name, hashes.find(({ alg }) => alg === 'SHA-256').content]));
  if (listed.size === 0) return ['The inventory lists no files.'];

  const present = listFiles(folder);
  if (present.length === 0) return [`'${folder}' has no files.`];
  const differences = present.flatMap(file => {
    if (!listed.has(file)) return [`'${file}' is not in the inventory.`];
    return listed.get(file) === sha256(path.join(folder, file)) ? [] : [`'${file}' does not have the content in the inventory.`];
  });
  if (complete) {
    const found = new Set(present);
    differences.push(...[...listed.keys()].filter(file => !found.has(file)).map(file => `'${file}' is missing.`));
  }
  return differences;
}

function create(version, runtime, folder, output) {
  const assets = project => path.join(repository, 'src', project, 'obj', 'project.assets.json');
  const installed = readdirSync(path.join(repository, 'src')).filter(name => /^Vela\.(\w+\.)?Runtime$/.test(name));
  for (const project of installed) {
    execFileSync('dotnet', ['restore', path.join(repository, 'src', project, `${project}.csproj`)], { stdio: ['ignore', 'ignore', 'inherit'] });
  }

  const sbom = createSbom({
    version,
    runtime,
    files: listFiles(folder).map(name => ({ name, sha256: sha256(path.join(folder, name)) })),
    included: programs.flatMap(project => readPackages(assets(project), runtime)),
    optional: installed.flatMap(project => readPackages(assets(project))),
  });
  writeFileSync(output, `${JSON.stringify(sbom, null, 2)}\n`);
  console.log(`${output}: ${sbom.components.length} components`);
}

function check(sbomFile, folder, option) {
  const differences = compare(JSON.parse(readFileSync(sbomFile, 'utf8')), folder, option === '--complete');
  for (const difference of differences) console.error(difference);
  if (differences.length > 0) process.exitCode = 1;
  else console.log(`${folder} matches ${path.basename(sbomFile)}.`);
}

if (process.argv[1] && realpathSync(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [command, ...values] = process.argv.slice(2);
  if (command === 'create' && values.length === 4) create(...values);
  else if (command === 'check' && (values.length === 2 || (values.length === 3 && values[2] === '--complete'))) check(...values);
  else {
    console.error('Usage: sbom.mjs create VERSION RUNTIME PUBLISH_DIRECTORY OUTPUT_FILE | check SBOM_FILE INSTALL_DIRECTORY [--complete]');
    process.exitCode = 2;
  }
}
