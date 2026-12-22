import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { WASI } from 'node:wasi';

const [reactor, command] = await Promise.all(process.argv.slice(2).map(path => readFile(path)));
const { instance, module } = await WebAssembly.instantiate(reactor);
const api = instance.exports;
assert.deepEqual(WebAssembly.Module.imports(module), []);
assert.equal(api.vela_main(), 0);
const data = new DataView(api.memory.buffer);
api.vela_restock(2, 19.5, 2.5, 7, 256, 264, 272);
assert.equal(data.getInt32(256, true), 9);
assert.equal(data.getFloat64(264, true), 19.5);
assert.equal(data.getFloat64(272, true), 2.5);
assert.throws(() => api.vela_restock(2, 19.5, 2.5, 7, 0, 264, 272), WebAssembly.RuntimeError);
assert.equal(api.vela_steps(-2147483647, -2147483648, -2), 1);
assert.equal(api.vela_steps(2147483647, 2147483647, 1), 1);
assert.equal(api.vela_steps(9, 1, 2), 0);
assert.equal(api.vela_steps(0, 1000, 1), 100);
assert.equal(api.vela_quote_order(0, 4.0, 1.0, 0), 0);
for (let n = 0; n < 1000; n++) {
  assert.equal(api.vela_classify(n), Math.min(n + 1, 4) * 10);
  assert.equal(api.vela_mixed(-n, 0.5, n & 1), n === 0 ? 0 : (n & 1 ? -n / 2 : -n));
  assert.equal(api.vela_checked_units(n), 2 * n);
  assert.equal(api.vela_units(n), n + 4);
  const m = Math.min(n, 100);
  assert.equal(api.vela_subtotal(n), m * (m + 1) / 2 - (n >= 4 ? 4 : 0));
  assert.equal(api.vela_valid(100, n), Number(n !== 0 && Math.trunc(100 / n) > 1));
}
assert.equal(api.vela_active(1, 1.25, 1.25), 1);
assert.equal(api.vela_active(0, 1.25, 1), 0);
assert.equal(api.vela_extend(-1), 4294967295n);
assert.equal(api.vela_twice(3000000000n), 6000000000n);
assert.equal(api.vela_remainder(-2147483648, -1), 0);
assert.equal(api.vela_mask(-1, 31), 1);
assert.equal(api.vela_ratio(1, 2), 0.5);
for (const trap of [
  () => api.vela_steps(0, 5, 0),
  () => api.vela_quote_order(1, 4.0, 1.0, 0),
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
