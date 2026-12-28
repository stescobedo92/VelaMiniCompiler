using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;

internal static class Program
{
    static int Next(int k) => (int)((long)k * 48271 % 2147483647);

    static long Json()
    {
        var output = new StringBuilder("[");
        int k = 1;
        for (int i = 0; i < 80000; i++)
        {
            k = Next(k);
            if (i > 0)
                output.Append(',');
            output.Append("{\"id\":").Append(i).Append(",\"name\":\"item ").Append(k % 1000)
                .Append("\",\"price\":").Append(k % 500).Append(".25,\"tags\":[\"a\",\"bc\"],\"active\":true}");
        }
        output.Append(']');
        var parser = new Parser(output.ToString());
        parser.Value();
        return (long)parser.Total + parser.Items;
    }

    static void HeapPush(List<long> heap, long value)
    {
        heap.Add(value);
        int i = heap.Count - 1;
        while (i > 0)
        {
            int parent = (i - 1) / 2;
            if (heap[parent] <= value)
                break;
            heap[i] = heap[parent];
            i = parent;
        }
        heap[i] = value;
    }

    static long HeapPop(List<long> heap)
    {
        long top = heap[0];
        long last = heap[^1];
        heap.RemoveAt(heap.Count - 1);
        int count = heap.Count;
        if (count == 0)
            return top;
        int i = 0;
        while (true)
        {
            int child = 2 * i + 1;
            if (child >= count)
                break;
            if (child + 1 < count && heap[child + 1] < heap[child])
                child++;
            if (heap[child] >= last)
                break;
            heap[i] = heap[child];
            i = child;
        }
        heap[i] = last;
        return top;
    }

    static long Dijkstra()
    {
        int n = 500;
        var cost = new int[n * n];
        var distance = new int[n * n];
        int k = 1;
        for (int i = 0; i < cost.Length; i++)
        {
            k = Next(k);
            cost[i] = k % 9 + 1;
        }
        Array.Fill(distance, int.MaxValue);
        var heap = new List<long>();
        distance[0] = 0;
        HeapPush(heap, 0);
        while (heap.Count > 0)
        {
            long entry = HeapPop(heap);
            int node = (int)(entry % 1048576), d = (int)(entry / 1048576);
            if (d > distance[node])
                continue;
            int row = node / n, column = node % n;
            for (int side = 0; side < 4; side++)
            {
                int r = row, c = column;
                if (side == 0)
                    r--;
                else if (side == 1)
                    r++;
                else if (side == 2)
                    c--;
                else
                    c++;
                if (r >= 0 && r < n && c >= 0 && c < n)
                {
                    int next = r * n + c, reached = d + cost[next];
                    if (reached < distance[next])
                    {
                        distance[next] = reached;
                        HeapPush(heap, (long)reached * 1048576 + next);
                    }
                }
            }
        }
        long total = 0;
        foreach (int d in distance)
            total += d;
        return total;
    }

    static long Life()
    {
        int n = 256;
        var cells = new int[n * n];
        var next = new int[n * n];
        int k = 1;
        for (int i = 0; i < cells.Length; i++)
        {
            k = Next(k);
            cells[i] = k % 3 == 0 ? 1 : 0;
        }
        for (int round = 0; round < 200; round++)
        {
            for (int r = 0; r < n; r++)
            {
                int up = (r + n - 1) % n * n, down = (r + 1) % n * n, row = r * n;
                for (int c = 0; c < n; c++)
                {
                    int left = c == 0 ? n - 1 : c - 1, right = c == n - 1 ? 0 : c + 1;
                    int near = cells[up + left] + cells[up + c] + cells[up + right] + cells[row + left] + cells[row + right] + cells[down + left] + cells[down + c] + cells[down + right];
                    next[row + c] = near == 3 || near == 2 && cells[row + c] == 1 ? 1 : 0;
                }
            }
            (cells, next) = (next, cells);
        }
        long alive = 0;
        for (int i = 0; i < cells.Length; i++)
            alive += (long)cells[i] * (i % 7 + 1);
        return alive;
    }

    static long Lz()
    {
        int n = 1000000;
        var data = new int[n];
        int k = 1;
        for (int p = 0; p < n; p++)
        {
            k = Next(k);
            data[p] = p < 64 || k % 16 == 0 ? k % 26 : data[p - 31 - k % 2];
        }
        var head = new int[65536];
        Array.Fill(head, -1);
        var tokens = new List<int>();
        int i = 0;
        while (i < n)
        {
            int length = 0, back = 0;
            if (i + 3 < n)
            {
                int hash = (data[i] * 1489 + data[i + 1] * 331 + data[i + 2] * 31) % 65536;
                int candidate = head[hash];
                head[hash] = i;
                if (candidate >= 0)
                {
                    while (length < 255 && i + length < n && data[candidate + length] == data[i + length])
                        length++;
                    back = i - candidate;
                }
            }
            if (length >= 4)
            {
                tokens.Add(back);
                tokens.Add(length);
                i += length;
            }
            else
            {
                tokens.Add(0);
                tokens.Add(data[i]);
                i++;
            }
        }
        var copy = new int[n];
        int at = 0;
        for (int t = 0; t < tokens.Count; t += 2)
        {
            int back = tokens[t], length = tokens[t + 1];
            if (back == 0)
                copy[at++] = length;
            else
                for (int j = 0; j < length; j++, at++)
                    copy[at] = copy[at - back];
        }
        long check = 0;
        foreach (int value in copy)
            check = (check * 31 + value) % 1000000007;
        return check + tokens.Count;
    }

    static long Vm()
    {
        int[] code = [0, 0, 2, 0, 0, 0, 2, 1, 1, 1, 0, 1500000, 6, 0, 7, 36, 1, 0, 1, 1, 0, 3, 4, 0, 3, 0, 0, 1000003, 5, 0, 2, 0, 8, 38, 9, 0, 9, 0, 1, 1, 0, 1, 3, 0, 2, 1, 8, 8];
        var stack = new int[16];
        var slots = new int[4];
        int top = 0, at = 0;
        while (true)
        {
            int operation = code[at], argument = code[at + 1];
            at += 2;
            switch (operation)
            {
                case 0: stack[top++] = argument; break;
                case 1: stack[top++] = slots[argument]; break;
                case 2: slots[argument] = stack[--top]; break;
                case 3: top--; stack[top - 1] += stack[top]; break;
                case 4: top--; stack[top - 1] *= stack[top]; break;
                case 5: top--; stack[top - 1] %= stack[top]; break;
                case 6: top--; stack[top - 1] = stack[top - 1] < stack[top] ? 1 : 0; break;
                case 7:
                    if (stack[--top] == 0)
                        at = argument;
                    break;
                case 8: at = argument; break;
                default: return slots[0];
            }
        }
    }

    static long Bigint()
    {
        var limbs = new List<long> { 1 };
        for (int factor = 2; factor <= 5000; factor++)
        {
            long carry = 0;
            for (int i = 0; i < limbs.Count; i++)
            {
                long value = limbs[i] * factor + carry;
                limbs[i] = value % 1000000000;
                carry = value / 1000000000;
            }
            while (carry > 0)
            {
                limbs.Add(carry % 1000000000);
                carry /= 1000000000;
            }
        }
        long digits = 0;
        foreach (long limb in limbs)
            for (long rest = limb; rest > 0; rest /= 10)
                digits += rest % 10;
        return digits;
    }

    static uint Right(uint x, int n) => BitOperations.RotateRight(x, n);

    static long Hash32()
    {
        int seed = 1;
        var constants = new uint[64];
        for (int i = 0; i < 64; i++)
            constants[i] = (uint)(seed = Next(seed));
        var state = new uint[8];
        for (int i = 0; i < 8; i++)
            state[i] = (uint)(seed = Next(seed));
        var w = new uint[64];
        for (int block = 0; block < 60000; block++)
        {
            for (int i = 0; i < 16; i++)
                w[i] = (uint)block * 2654435u + (uint)i * 40503u;
            for (int i = 16; i < 64; i++)
            {
                uint s0 = Right(w[i - 15], 7) ^ Right(w[i - 15], 18) ^ (w[i - 15] >> 3);
                uint s1 = Right(w[i - 2], 17) ^ Right(w[i - 2], 19) ^ (w[i - 2] >> 10);
                w[i] = w[i - 16] + s0 + w[i - 7] + s1;
            }
            uint a = state[0], b = state[1], c = state[2], d = state[3], e = state[4], f = state[5], g = state[6], h = state[7];
            for (int i = 0; i < 64; i++)
            {
                uint s1 = Right(e, 6) ^ Right(e, 11) ^ Right(e, 25);
                uint choice = (e & f) ^ (~e & g);
                uint t1 = h + s1 + choice + constants[i] + w[i];
                uint s0 = Right(a, 2) ^ Right(a, 13) ^ Right(a, 22);
                uint majority = (a & b) ^ (a & c) ^ (b & c);
                h = g;
                g = f;
                f = e;
                e = d + t1;
                d = c;
                c = b;
                b = a;
                a = t1 + s0 + majority;
            }
            state[0] += a;
            state[1] += b;
            state[2] += c;
            state[3] += d;
            state[4] += e;
            state[5] += f;
            state[6] += g;
            state[7] += h;
        }
        uint result = 0;
        foreach (uint s in state)
            result ^= s;
        return result;
    }

    static int RootOf(int[] parents, int x)
    {
        while (parents[x] != x)
        {
            parents[x] = parents[parents[x]];
            x = parents[x];
        }
        return x;
    }

    static long Kruskal()
    {
        int n = 100000, k = 1;
        var edges = new List<Edge>();
        for (int i = 0; i < 400000; i++)
        {
            k = Next(k);
            int a = k % n;
            k = Next(k);
            int b = k % n;
            k = Next(k);
            edges.Add(new Edge(a, b, k % 1000000));
        }
        var parents = new int[n];
        for (int i = 0; i < n; i++)
            parents[i] = i;
        long total = 0;
        edges.Sort((a, b) => a.Weight.CompareTo(b.Weight));
        foreach (var edge in edges)
        {
            int a = RootOf(parents, edge.From), b = RootOf(parents, edge.To);
            if (a != b)
            {
                parents[a] = b;
                total += edge.Weight;
            }
        }
        return total;
    }

    static long Bst()
    {
        int k = Next(1);
        var root = new Tree(k);
        long depth = 0;
        for (int i = 0; i < 200000; i++)
        {
            k = Next(k);
            var node = root;
            while (k != node.Key)
            {
                depth++;
                ref var side = ref (k < node.Key ? ref node.Left : ref node.Right);
                if (side is null)
                {
                    side = new Tree(k);
                    break;
                }
                node = side;
            }
        }
        return depth;
    }

    static long Knapsack()
    {
        int capacity = 100000, k = 1;
        var best = new int[capacity + 1];
        for (int item = 0; item < 200; item++)
        {
            k = Next(k);
            int weight = k % 5000 + 1;
            k = Next(k);
            int value = k % 1000 + 1;
            for (int c = capacity; c >= weight; c--)
            {
                int taken = best[c - weight] + value;
                if (taken > best[c])
                    best[c] = taken;
            }
        }
        return best[capacity];
    }

    static long Lu()
    {
        int n = 450, k = 1;
        var a = new double[n * n];
        for (int i = 0; i < a.Length; i++)
        {
            k = Next(k);
            a[i] = k % 1000 / 10.0 + 1.0;
        }
        double sum = 0;
        for (int c = 0; c < n; c++)
        {
            int pivot = c;
            for (int r = c + 1; r < n; r++)
                if (Math.Abs(a[r * n + c]) > Math.Abs(a[pivot * n + c]))
                    pivot = r;
            if (pivot != c)
                for (int j = 0; j < n; j++)
                    (a[c * n + j], a[pivot * n + j]) = (a[pivot * n + j], a[c * n + j]);
            double diagonal = a[c * n + c];
            sum += Math.Abs(diagonal);
            for (int r = c + 1; r < n; r++)
            {
                double factor = a[r * n + c] / diagonal;
                for (int j = c; j < n; j++)
                    a[r * n + j] -= factor * a[c * n + j];
            }
        }
        return (long)(sum * 10.0);
    }

    static long Logs()
    {
        var output = new StringBuilder();
        int k = 1;
        for (int i = 0; i < 100000; i++)
        {
            k = Next(k);
            output.Append("2026-01-02 user").Append(k % 2000).Append(" GET /page/").Append(i % 50)
                .Append(" 200 ").Append(k % 10000).Append('\n');
        }
        var usages = new Dictionary<string, Usage>();
        foreach (var line in output.ToString().Split('\n'))
        {
            if (line.Length == 0)
                continue;
            var fields = line.Split(' ');
            if (!usages.TryGetValue(fields[1], out var usage))
                usages[fields[1]] = usage = new Usage { Name = fields[1], Order = usages.Count };
            usage.Requests++;
            usage.Bytes += int.Parse(fields[5], CultureInfo.InvariantCulture);
        }
        var sorted = usages.Values.ToList();
        sorted.Sort((a, b) => a.Bytes != b.Bytes ? b.Bytes.CompareTo(a.Bytes) : a.Order.CompareTo(b.Order));
        long result = 0;
        foreach (var usage in sorted)
            result = (result * 31 + usage.Bytes + usage.Requests + usage.Name.Length) % 1000000007;
        return result;
    }

    static long Collatz()
    {
        int longest = 0, best = 0;
        for (int start = 1; start < 300000; start++)
        {
            long n = start;
            int steps = 0;
            while (n != 1)
            {
                n = n % 2 == 0 ? n / 2 : 3 * n + 1;
                steps++;
            }
            if (steps > longest)
            {
                longest = steps;
                best = start;
            }
        }
        return (long)best * 1000 + longest;
    }

    static long Rpn()
    {
        Token[] operations = [new Add(), new Subtract(), new Average(), new Average()];
        var tokens = new List<Token> { new Number(1) };
        int k = 1;
        for (int i = 0; i < 200000; i++)
        {
            k = Next(k);
            tokens.Add(new Number(k % 100));
            tokens.Add(operations[k % 4]);
        }
        var stack = new double[8];
        double total = 0;
        for (int round = 0; round < 20; round++)
        {
            int top = 0;
            foreach (var token in tokens)
                switch (token)
                {
                    case Number number: stack[top++] = number.Value; break;
                    case Add: top--; stack[top - 1] += stack[top]; break;
                    case Subtract: top--; stack[top - 1] -= stack[top]; break;
                    default: top--; stack[top - 1] = (stack[top - 1] + stack[top]) * 0.5; break;
                }
            total += stack[0];
        }
        return (long)(total * 10.0);
    }

    static string? chosen;

    static void Run(string name, Func<long> work)
    {
        if (chosen is not null && chosen != name)
            return;
        double best = double.MaxValue;
        long result = 0;
        for (int i = 0; i < 5; i++)
        {
            long start = Stopwatch.GetTimestamp();
            result = work();
            best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name} {best:F1} {result}"));
    }

    static void Main(string[] args)
    {
        chosen = args.Length > 0 ? args[0] : null;
        Run("json", Json);
        Run("dijkstra", Dijkstra);
        Run("life", Life);
        Run("lz", Lz);
        Run("vm", Vm);
        Run("bigint", Bigint);
        Run("hash32", Hash32);
        Run("kruskal", Kruskal);
        Run("bst", Bst);
        Run("knapsack", Knapsack);
        Run("lu", Lu);
        Run("logs", Logs);
        Run("collatz", Collatz);
        Run("rpn", Rpn);
    }
}

sealed class Parser(string source)
{
    int position;

    public double Total;
    public int Items;

    public void Value()
    {
        char c = source[position];
        if (c == '{')
        {
            position++;
            while (true)
            {
                Text();
                position++;
                Value();
                if (source[position++] == '}')
                    return;
            }
        }
        if (c == '[')
        {
            position++;
            while (true)
            {
                Value();
                if (source[position++] == ']')
                    return;
            }
        }
        if (c == '"')
            Text();
        else if (c == 't')
        {
            position += 4;
            Items++;
        }
        else
            Number();
    }

    void Text()
    {
        position++;
        while (source[position] != '"')
        {
            position++;
            Items++;
        }
        position++;
    }

    void Number()
    {
        double number = 0;
        char c = source[position];
        while (c is >= '0' and <= '9')
        {
            number = number * 10 + (c - '0');
            c = source[++position];
        }
        if (c == '.')
        {
            double scale = 0.1;
            c = source[++position];
            while (c is >= '0' and <= '9')
            {
                number += (c - '0') * scale;
                scale *= 0.1;
                c = source[++position];
            }
        }
        Total += number;
    }
}

readonly record struct Edge(int From, int To, int Weight);

sealed class Tree(int key)
{
    public readonly int Key = key;
    public Tree? Left, Right;
}

sealed class Usage
{
    public required string Name;
    public int Order, Requests;
    public long Bytes;
}

abstract record Token;
sealed record Number(double Value) : Token;
sealed record Add : Token;
sealed record Subtract : Token;
sealed record Average : Token;
