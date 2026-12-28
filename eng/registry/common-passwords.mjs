// Writes src/Vela.Registry.Server/CommonPasswords.txt.gz, the passwords that the registry refuses because everybody tries them.
//
//   node eng/registry/common-passwords.mjs
//
// The source is the list of the 100,000 passwords most used in breaches, which the National Cyber Security Centre of the
// United Kingdom and Have I Been Pwned published. The file keeps those that the other rules of the registry would accept.
// It is compressed because many of them are offensive.
import { createHash } from "node:crypto";
import { writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { gzipSync } from "node:zlib";

const commit = "19ed1ea63c55901410703d6529ff35adc03b5247";
const source = `https://raw.githubusercontent.com/danielmiessler/SecLists/${commit}`;
const target = join(dirname(fileURLToPath(import.meta.url)), "..", "..", "src", "Vela.Registry.Server", "CommonPasswords.txt.gz");

// The limits of AccountService.EnsurePassword.
const minLength = 10;
const minDistinct = 5;

const list = await download("Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt", "c2e5696882c603b76bb67a47ee970897e5a76fc4c3f5547abe3d0ca340c576e0");
const license = await download("LICENSE", "3dbdc93d5f8829de0941744841730a09c106d0732e5ae0e98ca1d77be7ded66c");
const passwords = new Set(list.split("\n").map(line => line.toLowerCase()).filter(line => line.length >= minLength && new Set(line).size >= minDistinct));
const header = [`From SecLists, ${source}`, "", ...license.trim().split("\n")].map(line => `# ${line}`.trimEnd());
writeFileSync(target, gzipSync([...header, ...[...passwords].sort(), ""].join("\n"), { level: 9 }));
console.log(`${passwords.size} passwords in ${target}`);

async function download(path, sha256) {
  const response = await fetch(`${source}/${path}`);
  if (!response.ok) {
    throw new Error(`${path}: ${response.status}`);
  }

  const content = Buffer.from(await response.arrayBuffer());
  const actual = createHash("sha256").update(content).digest("hex");
  if (actual !== sha256) {
    throw new Error(`${path} has the hash ${actual}, not ${sha256}.`);
  }

  return content.toString("utf8").replaceAll("\r\n", "\n");
}
