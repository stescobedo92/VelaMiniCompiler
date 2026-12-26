// p95 is the nearest rank, including the maximum when fewer than twenty rounds were run.
export function summarize(samples) {
  if (!samples.length || samples.some(value => !Number.isFinite(value) || value < 0)) {
    throw new Error("Expected non-negative, finite measurements.");
  }
  const sorted = [...samples].sort((a, b) => a - b);
  const last = sorted.length - 1;
  return {
    median: (sorted[Math.floor(last / 2)] + sorted[Math.ceil(last / 2)]) / 2,
    p95: sorted[Math.ceil(sorted.length * 0.95) - 1],
  };
}

export const improvement = (before, after) => before === 0 ? null : 100 * (before - after) / before;

// Give a short test the same weight as a long one. Never silently drop a zero or missing timing.
export function overallImprovement(tests, before, after) {
  if (!tests.length) return null;
  let sum = 0;
  for (const test of tests) {
    const a = before[test]?.median;
    const b = after[test]?.median;
    if (!Number.isFinite(a) || !Number.isFinite(b) || a <= 0 || b <= 0) return null;
    sum += Math.log(b / a);
  }
  return -100 * Math.expm1(sum / tests.length);
}

// These routes always return 200. A redirect, a transport error or an empty interval
// must not be reported as an improvement in throughput.
export function httpMeasurements(result) {
  const { req1xx, req2xx, req3xx, req4xx, req5xx, others, errors, rps, latency } = result;
  if (!Number.isSafeInteger(req2xx) || req2xx <= 0 || errors?.length ||
      [req1xx, req3xx, req4xx, req5xx, others].some(count => count !== 0)) {
    throw new Error("Expected successful HTTP responses throughout the measured interval.");
  }
  const [median, p95, p99] = [50, 95, 99].map(rank => latency?.percentiles?.[rank]);
  if (!Number.isFinite(rps?.mean) || rps.mean <= 0 || ![median, p95, p99].every(Number.isFinite) ||
      median < 0 || p95 < median || p99 < p95) {
    throw new Error("Missing or invalid throughput or latency measurements.");
  }
  return {
    requestsPerSecond: Math.round(rps.mean), successfulRequests: req2xx,
    medianMs: median / 1000, p95Ms: p95 / 1000, slowest1PercentMs: p99 / 1000,
  };
}
