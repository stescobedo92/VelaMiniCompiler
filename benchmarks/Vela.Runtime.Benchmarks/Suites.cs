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
    private const int ConsecutiveCount = 1_000_000;

    /// <summary>The measured workloads, in a fixed order. Inputs are generated here, before any timing.</summary>
    internal static (string Name, Func<long> Workload)[] All(string location)
    {
        var random = Ints(Pattern.Random, SortCount, new Rng(99));
        var sorted = Ints(Pattern.Sorted, SortCount, new Rng(99));
        var reversed = Ints(Pattern.Reversed, SortCount, new Rng(99));
        var fewValues = Ints(Pattern.FewValues, SortCount, new Rng(99));
        var nearlySorted = Ints(Pattern.NearlySorted, SortCount, new Rng(99));
        var comparatorData = Ints(Pattern.Random, SortCount, new Rng(31));
        var parallelData = Ints(Pattern.Random, ParallelCount, new Rng(71));

        var entries = new Entry[SortCount];
        var entryRng = new Rng(21);
        for (var index = 0; index < SortCount; index++)
        {
            entries[index] = new Entry(entryRng.Next(1_000), index);
        }

        var words = new string[TextCount];
        var wordRng = new Rng(41);
        for (var index = 0; index < TextCount; index++)
        {
            words[index] = Word(wordRng, 8);
        }

        var insertKeys = new int[MapCount];
        var insertRng = new Rng(51);
        for (var index = 0; index < MapCount; index++)
        {
            insertKeys[index] = insertRng.Next(MapCount * 4);
        }

        // A few keys in an order that the processor cannot guess, as in a count by category.
        var categories = Array.ConvertAll(insertKeys, static key => key % 25 * 37);

        var lookupMap = new VelaHashMap<int, int>(MapCount);
        for (var index = 0; index < MapCount; index++)
        {
            lookupMap.Set(index * 2, index);
        }

        var vocabulary = new string[1_024];
        var countRng = new Rng(61);
        for (var index = 0; index < vocabulary.Length; index++)
        {
            vocabulary[index] = Word(countRng, 6) + index;
        }

        var tokens = new int[MapCount];
        for (var index = 0; index < MapCount; index++)
        {
            tokens[index] = countRng.Next(vocabulary.Length);
        }

        var linesCorpus = Corpus(20_000);
        var sliceCorpus = Corpus(5_000);

        return
        [
            ("Sort Int random 100k", () => SortInts(random)),
            ("Sort Int sorted 100k", () => SortInts(sorted)),
            ("Sort Int reversed 100k", () => SortInts(reversed)),
            ("Sort Int few values 100k", () => SortInts(fewValues)),
            ("Sort Int nearly sorted 100k", () => SortInts(nearlySorted)),
            ("SortBy record key 100k", () => SortRecords(entries, location)),
            ("SortWith comparator 100k", () => SortWithComparator(comparatorData, location)),
            ("Sort Text random 50k", () => SortTexts(words)),
            ("Map Int insert 200k", () => MapInsert(insertKeys)),
            ("Map Int lookup hit+miss 200k", () => MapLookup(lookupMap)),
            ("Map Int consecutive keys 1M", () => MapConsecutive(ConsecutiveCount, location)),
            ("Map Int count of 25 keys 200k", () => MapCategories(categories, location)),
            ("Map Text word count 200k", () => MapWordCount(vocabulary, tokens, location)),
            ("Text split into lines (views)", () => TextLines(linesCorpus)),
            ("Text split into lines (texts)", () => VelaTextOperations.Lines(linesCorpus).Count),
            ("Text slice, trim, parse Int", () => TextSliceTrimParse(sliceCorpus, location)),
            ("Parallel sort Int 1M", () => ParallelSort(parallelData, location)),
        ];
    }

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

        var compared = VectorOf(Ints(Pattern.Random, 2_048, new Rng(13)));
        compared.SortWith(static (left, right) => right.CompareTo(left), location);
        for (var index = 1; index < compared.Count; index++)
        {
            Require(compared[index - 1] >= compared[index], "sort_with descending order");
        }

        var texts = new VelaVector<string>(5);
        foreach (var text in new[] { "pear", "apple", "plum", "apple", "fig" })
        {
            texts.Append(text);
        }

        texts.Sort();
        Require(
            texts[0] == "apple" && texts[1] == "apple" && texts[2] == "fig" && texts[3] == "pear" && texts[4] == "plum",
            "text sort order");

        var inserted = new VelaHashMap<int, int>(8);
        inserted.Set(2, 20);
        inserted.Set(4, 40);
        inserted.Set(2, 22);
        Require(inserted.Count == 2 && inserted.GetOr(2, -1) == 22, "map insert and replace");
        Require(inserted.TryGet(4).TryGetValue(out var hit) && hit == 40, "map lookup hit");
        Require(!inserted.TryGet(3).HasValue, "map lookup miss");

        Require(MapConsecutive(10_000, location) == 49_995_000, "map with consecutive keys");
        Require(MapCategories([5, 0, 5, 7, 5, 7], location) == 29, "map with a few keys");

        var corpus = Corpus(100);
        Require(VelaTextParts.SplitLines(corpus.AsSpan()).Count == 100, "line count (views)");
        Require(VelaTextOperations.Lines(corpus).Count == 100, "line count (texts)");
        Require(VelaTextView.TryParseInt(VelaTextView.Trim("  42 ".AsSpan())).Value == 42, "trim then parse");

        var fields = "alpha 12 beta 7";
        var expected = 0L;
        foreach (var field in fields.Split(' '))
        {
            expected += field.Trim().Length + (int.TryParse(field.Trim(), out var number) ? number & 3 : 0);
        }

        Require(TextSliceTrimParse(fields, location) == expected, "slice, trim and parse against the BCL");
    }

    private static long SortInts(int[] data)
    {
        var list = VectorOf(data);
        list.Sort();
        return list[0] + list[data.Length - 1] + (long)list[data.Length / 2];
    }

    private static long SortRecords(Entry[] entries, string location)
    {
        var list = new VelaVector<Entry>(entries.Length);
        foreach (var entry in entries)
        {
            list.Append(entry);
        }

        list.SortBy(static entry => entry.Key, location);
        return list[0].Key + list[entries.Length - 1].Key;
    }

    private static long SortWithComparator(int[] data, string location)
    {
        var list = VectorOf(data);
        list.SortWith(static (left, right) => left.CompareTo(right), location);
        return list[0] + list[data.Length - 1];
    }

    private static long SortTexts(string[] words)
    {
        var list = new VelaVector<string>(words.Length);
        foreach (var word in words)
        {
            list.Append(word);
        }

        list.Sort();
        return list[0].Length + list[words.Length - 1][0];
    }

    // The keys of a loop. The map must not take the ones that are next to each other to different parts of the memory.
    private static long MapConsecutive(int count, string location)
    {
        var map = new VelaHashMap<int, int>();
        for (var key = 0; key < count; key++)
        {
            map.Set(key, key);
        }

        var sum = 0L;
        for (var key = 0; key < count; key++)
        {
            sum += map.Get(key, location);
        }

        return sum;
    }

    private static long MapCategories(int[] keys, string location)
    {
        var counts = new VelaHashMap<int, int>();
        foreach (var key in keys)
        {
            _ = VelaHashMap.AddOr(counts, key, 0, 1, location);
        }

        var sum = 0L;
        foreach (var entry in counts)
        {
            sum += (long)entry.Key * entry.Value;
        }

        return sum;
    }

    private static long MapInsert(int[] keys)
    {
        var map = new VelaHashMap<int, int>(keys.Length);
        for (var index = 0; index < keys.Length; index++)
        {
            map.Set(keys[index], index);
        }

        return map.Count;
    }

    private static long MapLookup(VelaHashMap<int, int> map)
    {
        long checksum = 0;
        for (var index = 0; index < MapCount * 2; index++)
        {
            checksum += map.TryGet(index).TryGetValue(out var value) ? value & 7 : 1;
        }

        return checksum;
    }

    private static long MapWordCount(string[] vocabulary, int[] tokens, string location)
    {
        var counts = new VelaHashMap<string, int>(vocabulary.Length);
        foreach (var token in tokens)
        {
            _ = VelaHashMap.AddOr(counts, vocabulary[token], 0, 1, location);
        }

        long total = 0;
        foreach (var entry in counts)
        {
            total += entry.Value;
        }

        return total;
    }

    private static long TextSliceTrimParse(string corpus, string location)
    {
        var text = corpus.AsSpan();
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

    private static long ParallelSort(int[] data, string location)
    {
        var list = VectorOf(data);
        VelaParallel.Sort(list, location);
        return list[0] + list[data.Length - 1] + (long)list[data.Length / 2];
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
