import test from "node:test";
import assert from "node:assert/strict";
import { summarize, improvement, overallImprovement } from "./statistics.mjs";

test("statistics preserve the round order and use nearest-rank p95", () => {
  const samples = [6, 1, 3, 2];
  assert.deepEqual(summarize(samples), { median: 2.5, p95: 6 });
  assert.deepEqual(samples, [6, 1, 3, 2]);
  assert.equal(summarize([42]).median, 42);
  assert.equal(summarize(Array.from({ length: 20 }, (_, i) => i + 1)).p95, 19);
  assert.throws(() => summarize([]));
  assert.throws(() => summarize([NaN]));
});

test("a shorter time is a gain and a zero baseline cannot be compared", () => {
  assert.equal(improvement(4, 3), 25);
  assert.equal(improvement(4, 5), -25);
  assert.equal(improvement(0, 1), null);
});

test("the aggregate gives each test equal weight and requires both measurements", () => {
  const before = { slow: { median: 1000 }, fast: { median: 1 } };
  const after = { slow: { median: 500 }, fast: { median: 2 } };
  const tests = Object.keys(before);
  assert.ok(Math.abs(overallImprovement(tests, before, after)) < 1e-10);
  assert.equal(overallImprovement(["slow"], before, after), 50);
  assert.equal(overallImprovement(["fast"], before, after), -100);
  assert.equal(overallImprovement(tests, before, { slow: after.slow }), null);
  assert.equal(overallImprovement(["fast"], before, { fast: { median: 0 } }), null);
});
