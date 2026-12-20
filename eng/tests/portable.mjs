import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const bytes = await readFile(process.argv[2]);
const { instance } = await WebAssembly.instantiate(bytes);
const { vela_total, vela_main } = instance.exports;
assert.equal(vela_main(), 0);
for (let i = 0; i < 1000; i++) {
  assert.equal(vela_total(i, 12, 7), i * 12 - 7);
}
assert.throws(() => vela_total(2147483647, 2, 0), WebAssembly.RuntimeError);
assert.throws(() => vela_total(-2147483648, 1, 1), WebAssembly.RuntimeError);
console.log('WebAssembly matched 1000 integer cases and trapped both overflows.');
