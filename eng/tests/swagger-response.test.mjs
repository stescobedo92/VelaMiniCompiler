import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { runInNewContext } from 'node:vm';

// Run the formatter embedded in the offline UI, without a browser or a duplicate implementation.
const source = readFileSync(new URL('../../src/Vela.Http.Runtime/VelaSwaggerUi.cs', import.meta.url), 'utf8');
const formatter = source.slice(source.indexOf('function prettyJson('), source.indexOf('function exampleText('));
const pretty = runInNewContext('(' + formatter + ')');

test('the live response pane and examples use the same formatter', () => {
  assert.match(source, /output\.textContent\s*=\s*prettyJson\(text\)/);
  assert.match(source, /typeof value==="string"\?prettyJson\(value\)/);
});

test('pretty prints an array of tasks and an error object with two-space indentation', () => {
  for (const value of [[{ id: 1, titulo: 'a, b: [] {} "test" \\ c' }, { id: 2, tags: [] }], { error: 'id_invalido' }]) {
    assert.equal(pretty(JSON.stringify(value)), JSON.stringify(value, null, 2));
  }
});

test('keeps the original precision, strings and repeated keys', () => {
  const input = '{"id":9223372036854775807,"price":5.00000000100,"id":0,"s":"  ,:{}  "}';
  assert.equal(pretty(input), '{\n  "id": 9223372036854775807,\n  "price": 5.00000000100,\n  "id": 0,\n  "s": "  ,:{}  "\n}');
});

test('leaves empty, plain text, invalid and deeply nested responses alone', () => {
  for (const input of ['', 'OK', '{bad}', '[]', '"quoted"', '['.repeat(150) + ']'.repeat(150)]) {
    assert.equal(pretty(input), input);
  }
});
