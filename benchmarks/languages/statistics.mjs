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
