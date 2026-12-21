import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { WASI } from 'node:wasi';

const [reactor, command] = await Promise.all(process.argv.slice(2).map(path => readFile(path)));
const { instance, module } = await WebAssembly.instantiate(reactor);
const api = instance.exports;
assert.deepEqual(WebAssembly.Module.imports(module), []);
assert.equal(api.vela_main(), 0);
for (let n = 0; n < 1000; n++) {
  const m = Math.min(n, 100);
  assert.equal(api.vela_subtotal(n), m * (m + 1) / 2 - (n >= 4 ? 4 : 0));
  assert.equal(api.vela_valid(100, n), Number(n !== 0 && Math.trunc(100 / n) > 1));
}
assert.equal(api.vela_active(1, 1.25, 1.25), 1);
assert.equal(api.vela_active(0, 1.25, 1), 0);
assert.equal(api.vela_twice(3000000000n), 6000000000n);
assert.equal(api.vela_remainder(-2147483648, -1), 0);
assert.equal(api.vela_mask(-1, 31), 1);
assert.equal(api.vela_ratio(1, 2), 0.5);
for (const trap of [
  () => api.vela_mask(1, -1),
  () => api.vela_mask(-1, 32),
  () => api.vela_twice(1n << 62n),
  () => api.vela_valid(-2147483648, -1),
  () => api.vela_remainder(3, 0),
  () => api.vela_ratio(1, 0),
  () => api.vela_scale(Number.MAX_VALUE, 2)
]) assert.throws(trap, WebAssembly.RuntimeError);

const wasi = new WASI({ version: 'preview1', returnOnExit: true });
const app = await WebAssembly.instantiate(command, { wasi_snapshot_preview1: wasi.wasiImport });
assert.deepEqual(WebAssembly.Module.imports(app.module).map(i => i.name), ['proc_exit']);
assert.equal(wasi.start(app.instance), 0);
console.log('Portable control flow, boundary checks and WASI exit passed.');
