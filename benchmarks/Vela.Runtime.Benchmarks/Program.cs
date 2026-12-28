using System.Diagnostics;
using System.Globalization;
using Vela.Runtime;

const int Iterations = 1_000_000;
const string Location = "bench.vela:1:1";
const int Samples = 15;
const double WarmUpMilliseconds = 400;
const double SampleMilliseconds = 20;

if (args.Contains("check") || args.Contains("--check"))
{
    BenchmarkSuites.Check(Location);
    Console.WriteLine("Benchmark suites check: all results verified.");
    return;
}

Console.WriteLine($"Vela runtime workloads ({Iterations:N0} iterations)");
Measure("Vector append", BenchmarkVectorAppend);
Measure("HashMap set and lookup", BenchmarkHashMapSetAndLookup);
Measure("RingBuffer enqueue and dequeue", BenchmarkRingBuffer);
Measure("Checked Int/Long arithmetic", BenchmarkCheckedArithmetic);
Measure("Checked numeric conversion", BenchmarkCheckedConversion);
Measure("Vector foreach (small vectors)", BenchmarkVectorIteration);
Measure("Array foreach (small arrays)", BenchmarkArrayIteration);
foreach (var suite in BenchmarkSuites.All(Location))
{
    Measure(suite.Name, suite.Workload);
}

// One run of most workloads takes less than a millisecond, so each sample repeats the workload until it is long enough for
// the clock. The warm-up fills the caches and says how many repetitions a sample needs.
static void Measure(string name, Func<long> workload)
{
    var warmUp = Stopwatch.StartNew();
    var runs = 0;
    long checksum;
    do
    {
        checksum = workload();
        runs++;
    }
    while (warmUp.Elapsed.TotalMilliseconds < WarmUpMilliseconds);

    var repetitions = Math.Max(1, (int)(runs * SampleMilliseconds / warmUp.Elapsed.TotalMilliseconds));
    var microseconds = new double[Samples];
    var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
    for (var sample = 0; sample < Samples; sample++)
    {
        var start = Stopwatch.GetTimestamp();
        for (var repetition = 0; repetition < repetitions; repetition++)
        {
            if (workload() != checksum)
            {
                throw new InvalidOperationException($"{name}: two runs gave different results.");
            }
        }

        microseconds[sample] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / repetitions;
    }

    var allocated = (GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore) / ((long)Samples * repetitions);
    Array.Sort(microseconds);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"{name}: {microseconds[Samples / 2]:N1} us [{microseconds[0]:N1}, {microseconds[^1]:N1}], {allocated:N0} bytes allocated (checksum {checksum})"));
}

static long BenchmarkVectorAppend()
{
    var values = new VelaVector<long>(Iterations);
    for (var index = 0; index < Iterations; index++)
    {
        values.Append(index);
    }

    return values.Count + values[Iterations - 1];
}

static long BenchmarkHashMapSetAndLookup()
{
    var values = new VelaHashMap<long, long>(Iterations);
    for (var index = 0; index < Iterations; index++)
    {
        values.Set(index, index);
    }

    long checksum = 0;
    for (var index = 0; index < Iterations; index++)
    {
        checksum += values.TryGet(index).Value;
    }

    return checksum;
}

static long BenchmarkRingBuffer()
{
    var values = new RingBuffer<long>(1024);
    long checksum = 0;
    for (var index = 0; index < Iterations; index++)
    {
        if (!values.TryEnqueue(index))
        {
            checksum += values.Dequeue().Value;
            _ = values.TryEnqueue(index);
        }
    }

    while (values.Dequeue().TryGetValue(out var value))
    {
        checksum += value;
    }

    return checksum;
}

// Mirrors the calls the compiler emits for `total = total + ((i % 1000) * 3 + 7 - 2) / 5`.
static long BenchmarkCheckedArithmetic()
{
    long total = 0;
    for (var index = 0; index < Iterations; index++)
    {
        var value = VelaNumeric.Multiply(index % 1000, 3, Location);
        value = VelaNumeric.Subtract(VelaNumeric.Add(value, 7, Location), 2, Location);
        value = VelaNumeric.Divide(value, 5, Location);
        total = VelaNumeric.Add(total, VelaNumeric.Negate((long)value, Location), Location);
    }

    return total;
}

static long BenchmarkCheckedConversion()
{
    long total = 0;
    for (var index = 0; index < Iterations; index++)
    {
        total += VelaNumeric.ToInt((long)index, Location);
    }

    return total;
}

// Generated `for value in items { ... }` loops lower to C# foreach over the runtime collection.
static long BenchmarkVectorIteration()
{
    var values = new VelaVector<long>(16);
    for (var index = 0; index < 16; index++)
    {
        values.Append(index);
    }

    long checksum = 0;
    for (var pass = 0; pass < Iterations / 10; pass++)
    {
        foreach (var value in values)
        {
            checksum += value;
        }
    }

    return checksum;
}

static long BenchmarkArrayIteration()
{
    var values = new VelaArray<long>(16);
    for (var index = 0; index < 16; index++)
    {
        values[index] = index;
    }

    long checksum = 0;
    for (var pass = 0; pass < Iterations / 10; pass++)
    {
        foreach (var value in values)
        {
            checksum += value;
        }
    }

    return checksum;
}
