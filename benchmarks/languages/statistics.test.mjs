import test from "node:test";
import assert from "node:assert/strict";
import {
  summarize, improvement, overallImprovement, httpMeasurements,
  seededRandom, shuffled, ratioInterval, aaNoise, verdict, geometricMeanRatio,
} from "./statistics.mjs";

test("statistics preserve the round order and use nearest-rank p95", () => {
  const samples = [6, 1, 3, 2];
  assert.deepEqual(summarize(samples), { n: 4, min: 1, median: 2.5, mad: 1, p95: 6 });
  assert.deepEqual(samples, [6, 1, 3, 2]);
  assert.equal(summarize([42]).median, 42);
  assert.equal(summarize([42]).mad, 0);
  assert.equal(summarize(Array.from({ length: 20 }, (_, i) => i + 1)).p95, 19);
  assert.throws(() => summarize([]));
  assert.throws(() => summarize([NaN]));
  assert.throws(() => summarize([-1]));
});

test("the seeded shuffle repeats, preserves the values and leaves the input alone", () => {
  const values = [1, 2, 3, 4, 5, 6, 7, 8];
  const first = shuffled(values, seededRandom(7));
  assert.deepEqual(first, shuffled(values, seededRandom(7)));
  assert.deepEqual([...first].sort((a, b) => a - b), values);
  assert.deepEqual(values, [1, 2, 3, 4, 5, 6, 7, 8]);
  assert.notDeepEqual(first, values);
});

test("a ratio interval is exact for constant samples and repeats for a seed", () => {
  const exact = ratioInterval([10, 10, 10, 10], [20, 20, 20, 20], { iterations: 200 });
  assert.deepEqual(exact, { ratio: 0.5, low: 0.5, high: 0.5 });
  const noisy = [9, 10, 11, 10, 9, 11, 10, 10];
  const other = [19, 20, 21, 20, 19, 21, 20, 20];
  const one = ratioInterval(noisy, other, { iterations: 500, seed: 3 });
  assert.deepEqual(one, ratioInterval(noisy, other, { iterations: 500, seed: 3 }));
  assert.ok(one.low <= one.ratio && one.ratio <= one.high);
  assert.ok(one.low < one.high);
  assert.equal(ratioInterval([0, 0], [1, 1], { iterations: 200 }), null);
  const withZeros = ratioInterval([0, 0, 10, 10, 10], [0, 0, 10, 10, 10], { iterations: 2000, seed: 1 });
  assert.ok(withZeros === null || (Number.isFinite(withZeros.low) && Number.isFinite(withZeros.high) && withZeros.low <= withZeros.ratio && withZeros.ratio <= withZeros.high));
  assert.notEqual(verdict(withZeros), "win");
  assert.equal(ratioInterval([90], [100], { iterations: 200 }), null);
  assert.equal(ratioInterval([90, 91, 92], [100, 101, 102], { iterations: 200 }), null);
  assert.throws(() => ratioInterval(noisy, other, { iterations: 10 }));
});

test("the A/A noise of constant samples is zero and short inputs give none", () => {
  assert.deepEqual(aaNoise([5, 5, 5, 5, 5, 5, 5, 5], { iterations: 200 }), { ratio: 1, low: 1, high: 1, noise: 0 });
  assert.equal(aaNoise([5, 5, 5]), null);
  assert.equal(aaNoise([5, 5, 5, 5, 5, 5]), null);
  const spread = aaNoise([8, 12, 11, 9, 9, 11, 12, 8], { iterations: 500, seed: 3 });
  assert.ok(spread.noise >= 0 && spread.low <= 1 && spread.high >= 1);
});

test("verdicts follow the win, tie and loss bands", () => {
  assert.equal(verdict({ ratio: 0.9, low: 0.85, high: 0.96 }), "win");
  assert.equal(verdict({ ratio: 0.96, low: 0.9, high: 1.01 }), "tie");
  assert.equal(verdict({ ratio: 1.02, low: 0.99, high: 1.05 }), "tie");
  assert.equal(verdict({ ratio: 1.2, low: 1.1, high: 1.3 }), "loss");
  assert.equal(verdict({ ratio: 1.2, low: 0.9, high: 1.5 }), "tie");
  assert.equal(verdict({ ratio: 1.08, low: 1.02, high: 1.14 }, 0.1), "tie");
  assert.equal(verdict(null), "unknown");
});

test("the geometric mean ratio weighs each test the same", () => {
  const left = { a: { median: 50 }, b: { median: 200 } };
  const right = { a: { median: 100 }, b: { median: 100 } };
  assert.ok(Math.abs(geometricMeanRatio(["a", "b"], left, right) - 1) < 1e-12);
  assert.equal(geometricMeanRatio(["a"], left, right), 0.5);
  assert.equal(geometricMeanRatio(["a", "b"], left, { a: right.a }), null);
  assert.equal(geometricMeanRatio([], left, right), null);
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
