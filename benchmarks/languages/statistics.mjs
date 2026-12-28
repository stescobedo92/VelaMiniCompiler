function checked(samples) {
  if (!samples.length || samples.some(value => !Number.isFinite(value) || value < 0)) {
    throw new Error("Expected non-negative, finite measurements.");
  }
  return [...samples].sort((a, b) => a - b);
}

function middle(sorted) {
  const last = sorted.length - 1;
  return (sorted[Math.floor(last / 2)] + sorted[Math.ceil(last / 2)]) / 2;
}

/** Deterministic generator (mulberry32) so reports repeat without hiding the seed. */
export function seededRandom(seed = 0x5eed1) {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6d2b79f5) >>> 0;
    let value = state;
    value = Math.imul(value ^ (value >>> 15), value | 1);
    value ^= value + Math.imul(value ^ (value >>> 7), value | 61);
    return ((value ^ (value >>> 14)) >>> 0) / 4294967296;
  };
}

/** Fisher-Yates on a copy, driven by the caller's generator. */
export function shuffled(values, random) {
  const copy = [...values];
  for (let index = copy.length - 1; index > 0; index--) {
    const other = Math.floor(random() * (index + 1));
    [copy[index], copy[other]] = [copy[other], copy[index]];
  }
  return copy;
}

// mad is the raw median absolute deviation. p95 is the nearest rank, including
// the maximum when fewer than twenty rounds were run.
export function summarize(samples) {
  const sorted = checked(samples);
  const median = middle(sorted);
  return {
    n: samples.length,
    min: sorted[0],
    median,
    mad: middle(samples.map(value => Math.abs(value - median)).sort((a, b) => a - b)),
    p95: sorted[Math.ceil(sorted.length * 0.95) - 1],
  };
}

/**
 * Bootstrap 95% interval of median(left) / median(right); below 1, left is faster.
 * Returns null with fewer than four samples on a side, with a zero median, or when too
 * few resamples have positive medians, because the ratio then says nothing. Zero samples
 * can appear (a timer can report 0), so resamples whose median is zero are skipped and
 * only finite ratios are kept: the returned bounds are always finite and ordered.
 */
export function ratioInterval(left, right, { iterations = 10000, seed = 0x5eed1 } = {}) {
  const a = checked(left);
  const b = checked(right);
  if (a.length < 4 || b.length < 4) return null;
  const ratio = middle(a) === 0 || middle(b) === 0 ? null : middle(a) / middle(b);
  if (ratio === null) return null;
  if (!Number.isSafeInteger(iterations) || iterations < 100) {
    throw new Error("Expected at least 100 bootstrap iterations.");
  }
  const random = seededRandom(seed);
  const resample = (source) => Array.from({ length: source.length }, () => source[Math.floor(random() * source.length)]).sort((x, y) => x - y);
  const ratios = [];
  for (let index = 0; index < iterations; index++) {
    const numerator = middle(resample(left));
    const denominator = middle(resample(right));
    if (numerator > 0 && denominator > 0) ratios.push(numerator / denominator);
  }
  if (ratios.length < 100) return null;
  ratios.sort((x, y) => x - y);
  const at = (fraction) => ratios[Math.min(ratios.length - 1, Math.max(0, Math.ceil(ratios.length * fraction) - 1))];
  return { ratio, low: at(0.025), high: at(0.975) };
}

/**
 * A/A noise: interleaved halves of one sample set, compared as if they were
 * two versions. noise is the larger distance of the interval from 1.
 */
export function aaNoise(samples, options) {
  if (samples.length < 8) return null;
  const even = samples.filter((_, index) => index % 2 === 0);
  const odd = samples.filter((_, index) => index % 2 === 1);
  const interval = ratioInterval(even, odd, options);
  if (!interval) return null;
  return { ...interval, noise: Math.max(1 - interval.low, interval.high - 1) };
}

/**
 * Section 6.5 verdict for a Vela/rival interval. A win needs the whole
 * interval below 0.97; a loss needs the median beyond the tie band with the
 * whole interval above 1; the band is the A/A noise or 5%, whichever is larger.
 * The asymmetry is the spec's own: its win line (3% with the whole interval
 * clear) is sharper than its tie band (noise or 5%).
 */
export function verdict(interval, noise = 0.05) {
  if (!interval) return "unknown";
  if (interval.high < 0.97) return "win";
  const band = Math.max(noise, 0.05);
  return interval.ratio > 1 + band && interval.low > 1 ? "loss" : "tie";
}

/** Geometric mean of median ratios over tests, or null when any pair is missing. */
export function geometricMeanRatio(tests, numerator, denominator) {
  if (!tests.length) return null;
  let sum = 0;
  for (const test of tests) {
    const a = numerator[test]?.median;
    const b = denominator[test]?.median;
    if (!Number.isFinite(a) || !Number.isFinite(b) || a <= 0 || b <= 0) return null;
    sum += Math.log(a / b);
  }
  return Math.exp(sum / tests.length);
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
