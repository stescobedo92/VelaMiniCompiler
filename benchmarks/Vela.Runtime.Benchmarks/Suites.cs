using Vela.Runtime;

/// <summary>
/// Fixed sort, map, text and parallel workloads (Phase 1). Inputs come from a seeded generator, so every
/// run measures the same data. <see cref="Check"/> verifies the results without measuring.
/// </summary>
internal static class BenchmarkSuites
{
    private const int SortCount = 100_000;
    private const int TextCount = 50_000;
    private const int ParallelCount = 1_000_000;
    private const int MapCount = 200_000;

    /// <summary>The measured workloads, in a fixed order.</summary>
    internal static (string Name, Func<long> Workload)[] All(string location) =>
    [
        ("Sort Int random 100k", () => SortInts(Pattern.Random, SortCount)),
        ("Sort Int sorted 100k", () => SortInts(Pattern.Sorted, SortCount)),
        ("Sort Int reversed 100k", () => SortInts(Pattern.Reversed, SortCount)),
        ("Sort Int few values 100k", () => SortInts(Pattern.FewValues, SortCount)),
        ("Sort Int nearly sorted 100k", () => SortInts(Pattern.NearlySorted, SortCount)),
        ("SortBy record key 100k", () => SortRecords(location)),
        ("SortWith comparator 100k", () => SortWithComparator(location)),
        ("Sort Text random 50k", () => SortTexts()),
        ("Map Int insert 200k", () => MapInsert()),
        ("Map Int lookup hit+miss 200k", () => MapLookup()),
        ("Map Text word count 200k", () => MapWordCount(location)),
        ("Text split into lines (views)", () => TextLinesView()),
        ("Text split into lines (texts)", () => TextLinesTexts()),
        ("Text slice, trim, parse Int", () => TextSliceTrimParse(location)),
        ("Parallel sort Int 1M", () => ParallelSort(location)),
    ];

    /// <summary>Checks sortedness, stability, parallel equality, map counts and text counts on small inputs.</summary>
    /// <exception cref="InvalidOperationException">A result differs from the one computed here.</exception>
    internal static void Check(string location)
    {
        foreach (var pattern in Enum.GetValues<Pattern>())
        {
            var data = Ints(pattern, 1_024, new Rng(7));
            var list = VectorOf(data);
            list.Sort();
            RequireSorted(list, pattern.ToString());
            Require(Sum(list) == data.Sum(value => (long)value), $"sort changed the elements ({pattern})");
        }

        var records = new VelaVector<Entry>(256);
        var rng = new Rng(11);
        for (var index = 0; index < 256; index++)
        {
            records.Append(new Entry(rng.Next(4), index));
        }

        records.SortBy(static entry => entry.Key, location);
        for (var index = 1; index < records.Count; index++)
        {
            Require(records[index - 1].Key <= records[index].Key, "sort_by order");
            Require(records[index - 1].Key != records[index].Key || records[index - 1].Order < records[index].Order, "sort_by stability");
        }

        var serial = VectorOf(Ints(Pattern.Random, 10_000, new Rng(3)));
        var parallel = VectorOf(Ints(Pattern.Random, 10_000, new Rng(3)));
        serial.Sort();
        VelaParallel.Sort(parallel, location);
        for (var index = 0; index < serial.Count; index++)
        {
            Require(serial[index] == parallel[index], "parallel sort differs from serial sort");
        }

        var counts = new VelaHashMap<string, int>(16);
        foreach (var word in new[] { "a", "b", "a", "c", "b", "a" })
        {
            _ = VelaHashMap.AddOr(counts, word, 0, 1, location);
        }

        Require(counts.GetOr("a", 0) == 3 && counts.GetOr("b", 0) == 2 && counts.GetOr("c", 0) == 1, "word count");

        var corpus = Corpus(100);
        Require(VelaTextParts.SplitLines(corpus.AsSpan()).Count == 100, "line count (views)");
        Require(VelaTextOperations.Lines(corpus).Count >= 100, "line count (texts)");
        Require(VelaTextView.TryParseInt(VelaTextView.Trim("  42 ".AsSpan())).Value == 42, "trim then parse");
    }

    private static long SortInts(Pattern pattern, int count)
    {
        var list = VectorOf(Ints(pattern, count, new Rng(99)));
        list.Sort();
        return list[0] + list[count - 1] + (long)list[count / 2];
    }

    private static long SortRecords(string location)
    {
        var rng = new Rng(21);
        var list = new VelaVector<Entry>(SortCount);
        for (var index = 0; index < SortCount; index++)
        {
            list.Append(new Entry(rng.Next(1_000), index));
        }

        list.SortBy(static entry => entry.Key, location);
        return list[0].Key + list[SortCount - 1].Key;
    }

    private static long SortWithComparator(string location)
    {
        var list = VectorOf(Ints(Pattern.Random, SortCount, new Rng(31)));
        list.SortWith(static (left, right) => left.CompareTo(right), location);
        return list[0] + list[SortCount - 1];
    }

    private static long SortTexts()
    {
        var rng = new Rng(41);
        var list = new VelaVector<string>(TextCount);
        for (var index = 0; index < TextCount; index++)
        {
            list.Append(Word(rng, 8));
        }

        list.Sort();
        return list[0].Length + list[TextCount - 1][0];
    }

    private static long MapInsert()
    {
        var map = new VelaHashMap<int, int>(MapCount);
        var rng = new Rng(51);
        for (var index = 0; index < MapCount; index++)
        {
            map.Set(rng.Next(MapCount * 4), index);
        }

        return map.Count;
    }

    private static long MapLookup()
    {
        var map = new VelaHashMap<int, int>(MapCount);
        for (var index = 0; index < MapCount; index++)
        {
            map.Set(index * 2, index);
        }

        long checksum = 0;
        for (var index = 0; index < MapCount * 2; index++)
        {
            checksum += map.TryGet(index).TryGetValue(out var value) ? value & 7 : 1;
        }

        return checksum;
    }

    private static long MapWordCount(string location)
    {
        var vocabulary = new string[1_024];
        var rng = new Rng(61);
        for (var index = 0; index < vocabulary.Length; index++)
        {
            vocabulary[index] = Word(rng, 6) + index;
        }

        var counts = new VelaHashMap<string, int>(vocabulary.Length);
        for (var index = 0; index < MapCount; index++)
        {
            _ = VelaHashMap.AddOr(counts, vocabulary[rng.Next(vocabulary.Length)], 0, 1, location);
        }

        long total = 0;
        foreach (var entry in counts)
        {
            total += entry.Value;
        }

        return total;
    }

    private static long TextLinesView() => TextLines(Corpus(20_000));

    private static long TextLinesTexts() => VelaTextOperations.Lines(Corpus(20_000)).Count;

    private static long TextSliceTrimParse(string location)
    {
        var text = Corpus(5_000).AsSpan();
        long checksum = 0;
        var parts = VelaTextParts.Split(text, " ", location);
        for (var index = 0; index < parts.Count; index++)
        {
            var part = VelaTextView.Trim(parts.Get(index, location));
            checksum += part.Length;
            if (VelaTextView.TryParseInt(part).TryGetValue(out var value))
            {
                checksum += value & 3;
            }
        }

        return checksum;
    }

    private static long TextLines(string corpus)
    {
        var lines = VelaTextParts.SplitLines(corpus.AsSpan());
        long checksum = lines.Count;
        for (var index = 0; index < lines.Count; index++)
        {
            checksum += lines.Get(index, "bench.vela:1:1").Length & 1;
        }

        return checksum;
    }

    private static long ParallelSort(string location)
    {
        var list = VectorOf(Ints(Pattern.Random, ParallelCount, new Rng(71)));
        VelaParallel.Sort(list, location);
        return list[0] + list[ParallelCount - 1] + (long)list[ParallelCount / 2];
    }

    private static string Corpus(int lines)
    {
        var rng = new Rng(81);
        var parts = new string[lines];
        for (var index = 0; index < lines; index++)
        {
            parts[index] = $"word{rng.Next(500)} value {rng.Next(10_000)} end{index % 97}";
        }

        return string.Join('\n', parts);
    }

    private static string Word(Rng rng, int length)
    {
        var chars = new char[length];
        for (var index = 0; index < length; index++)
        {
            chars[index] = (char)('a' + rng.Next(26));
        }

        return new string(chars);
    }

    private static int[] Ints(Pattern pattern, int count, Rng rng)
    {
        var values = new int[count];
        for (var index = 0; index < count; index++)
        {
            values[index] = pattern switch
            {
                Pattern.Sorted => index,
                Pattern.Reversed => count - index,
                Pattern.FewValues => rng.Next(8),
                Pattern.NearlySorted => index,
                _ => rng.Next(int.MaxValue),
            };
        }

        if (pattern == Pattern.NearlySorted)
        {
            for (var swap = 0; swap < count / 100; swap++)
            {
                var left = rng.Next(count);
                var right = rng.Next(count);
                (values[left], values[right]) = (values[right], values[left]);
            }
        }

        return values;
    }

    private static VelaVector<int> VectorOf(int[] values)
    {
        var list = new VelaVector<int>(values.Length);
        foreach (var value in values)
        {
            list.Append(value);
        }

        return list;
    }

    private static long Sum(VelaVector<int> list)
    {
        long total = 0;
        foreach (var value in list)
        {
            total += value;
        }

        return total;
    }

    private static void RequireSorted(VelaVector<int> list, string pattern)
    {
        for (var index = 1; index < list.Count; index++)
        {
            Require(list[index - 1] <= list[index], $"not sorted ({pattern})");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Benchmark check failed: {message}.");
        }
    }

    private enum Pattern
    {
        Random,
        Sorted,
        Reversed,
        FewValues,
        NearlySorted,
    }

    private readonly record struct Entry(int Key, int Order);

    /// <summary>A seeded xoshiro-style generator. Its only job is repeatability.</summary>
    private sealed class Rng
    {
        private ulong _state;

        internal Rng(ulong seed) => _state = seed == 0 ? 0x9e3779b97f4a7c15UL : seed * 0x9e3779b97f4a7c15UL + 1;

        internal int Next(int bound)
        {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            return (int)(_state % (ulong)bound);
        }
    }
}
