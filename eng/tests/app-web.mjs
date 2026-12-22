import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';

const site = process.argv[2];
const html = await readFile(join(site, 'index.html'), 'utf8');
const manifest = JSON.parse(html.match(/id="manifest">(.+?)<\/script>/)[1]);
assert.deepEqual(manifest.actions, ['Receive', 'Dispatch', 'Reset']);
const bytes = await readFile(join(site, 'app.wasm'));
const offline = await readFile(join(site, 'offline.html'), 'utf8');
assert.deepEqual(Buffer.from(offline.match(/const embedded = "([^"]+)"/)[1], 'base64'), bytes);
const { instance, module } = await WebAssembly.instantiate(bytes);
assert.deepEqual(WebAssembly.Module.imports(module), []);
const api = instance.exports;
let state = api.vela_initial();
assert.equal(state, 12);
for (const [action, count, expected] of [[0, 1, 13], [1, 1, 12], [0, 50, 40], [1, 50, 0], [2, 1, 12]]) {
  for (let i = 0; i < count; i++) state = api.vela_update(state, action);
  assert.deepEqual(manifest.fields.map((_, i) => api.vela_view(state, i)),
    [expected, 40 - expected, expected * 25]);
}
console.log('WebAssembly actions, limits and all three fields passed');
