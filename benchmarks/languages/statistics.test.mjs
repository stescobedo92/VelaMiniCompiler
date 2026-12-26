import test from "node:test";
import assert from "node:assert/strict";
import { summarize, improvement, overallImprovement, httpMeasurements } from "./statistics.mjs";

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

test("HTTP reports milliseconds only for valid runs with successful requests", () => {
  const sample = {
    req1xx: 0, req2xx: 42, req3xx: 0, req4xx: 0, req5xx: 0, others: 0,
    rps: { mean: 21.1 }, latency: { percentiles: { 50: 110, 95: 200, 99: 340 } },
  };
  assert.deepEqual(httpMeasurements(sample), {
    requestsPerSecond: 21, successfulRequests: 42, medianMs: 0.11, p95Ms: 0.2, slowest1PercentMs: 0.34,
  });
  for (const bad of [{ req2xx: 0 }, { req3xx: 1 }, { req5xx: 2 }, { errors: [{}] }, { latency: {} }]) {
    assert.throws(() => httpMeasurements({ ...sample, ...bad }));
  }
});
