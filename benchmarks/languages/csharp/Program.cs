using System.Diagnostics;
using System.Text;

internal static class Program
{
    static int Next(int k) => (int)((long)k * 48271 % 2147483647);
    static int Fibonacci(int n) => n < 2 ? n : Fibonacci(n - 1) + Fibonacci(n - 2);
    static long Fib() => Fibonacci(40);

    static long Sieve()
    {
        int n = 20000000;
        var a = new bool[n + 1];
        int c = 0;
        for (int i = 2; i <= n; i++)
            if (!a[i])
            {
                c++;
                for (long j = (long)i * i; j <= n; j += i)
                    a[j] = true;
            }
        return c;
    }

    static long Matrix()
    {
        int n = 512;
        var a = new double[n * n];
        var b = new double[n * n];
        var c = new double[n * n];
        for (int i = 0; i < n * n; i++)
        {
            a[i] = i % 7;
            b[i] = i % 5;
        }
        for (int i = 0; i < n; i++)
            for (int k = 0; k < n; k++)
            {
                double x = a[i * n + k];
                for (int j = 0; j < n; j++)
                    c[i * n + j] += x * b[k * n + j];
            }
        double s = 0;
        foreach (var x in c)
            s += x;
        return (long)s;
    }

    sealed class Body
    {
        public double x, y, z, vx, vy, vz, m;
    }

    static long Nbody()
    {
        var b = new List<Body>();
        for (int i = 0; i < 5; i++)
            b.Add(new Body { x = i * 1.5 + 1, y = i * 0.7, z = i * 0.3, vx = 0.01 * i, vy = 0.02 * i, vz = 0.03, m = 1.0 + i });
        for (int s = 0; s < 2000000; s++)
        {
            for (int i = 0; i < 5; i++)
            {
                var p = b[i];
                for (int j = i + 1; j < 5; j++)
                {
                    var q = b[j];
                    double dx = p.x - q.x, dy = p.y - q.y, dz = p.z - q.z, d = dx * dx + dy * dy + dz * dz, g = 0.001 / (d * Math.Sqrt(d));
                    p.vx -= dx * q.m * g;
                    p.vy -= dy * q.m * g;
                    p.vz -= dz * q.m * g;
                    q.vx += dx * p.m * g;
                    q.vy += dy * p.m * g;
                    q.vz += dz * p.m * g;
                }
            }
            foreach (var p in b)
            {
                p.x += 0.001 * p.vx;
                p.y += 0.001 * p.vy;
                p.z += 0.001 * p.vz;
            }
        }
        return (long)(b[0].x * 1e6);
    }

    static long Map()
    {
        var m = new Dictionary<int, int>();
        int k = 1;
        for (int i = 0; i < 2000000; i++)
        {
            k = (int)((long)k * 48271 % 2147483647);
            m[k] = i;
        }
        long s = 0;
        k = 1;
        for (int i = 0; i < 2000000; i++)
        {
            k = (int)((long)k * 48271 % 2147483647);
            s += m[k];
        }
        return s;
    }

    sealed class Node(Node? l, Node? r)
    {
        public readonly Node? L = l, R = r;
    }

    static Node Make(int d) => d == 0 ? new(null, null) : new(Make(d - 1), Make(d - 1));
    static int Count(Node n) => n.L == null ? 1 : 1 + Count(n.L) + Count(n.R!);

    static long Trees()
    {
        long s = 0;
        for (int i = 0; i < 20; i++)
            s += Count(Make(17));
        return s;
    }

    static long Fannkuch()
    {
        const int n = 10;
        int[] p1 = new int[n], p = new int[n], c = new int[n];
        int checksum = 0, best = 0, index = 0, r = n;
        for (int i = 0; i < n; i++)
            p1[i] = i;
        while (true)
        {
            while (r != 1)
            {
                c[r - 1] = r;
                r--;
            }
            for (int i = 0; i < n; i++)
                p[i] = p1[i];
            int flips = 0, k = p[0];
            while (k != 0)
            {
                int lo = 0, hi = k;
                while (lo < hi)
                {
                    int t = p[lo];
                    p[lo] = p[hi];
                    p[hi] = t;
                    lo++;
                    hi--;
                }
                flips++;
                k = p[0];
            }
            if (flips > best)
                best = flips;
            if (index % 2 == 0)
                checksum += flips;
            else
                checksum -= flips;
            while (true)
            {
                if (r == n)
                    return (long)checksum * 1000 + best;
                int first = p1[0];
                for (int i = 0; i < r; i++)
                    p1[i] = p1[i + 1];
                p1[r] = first;
                c[r]--;
                if (c[r] > 0)
                    break;
                r++;
            }
            index++;
        }
    }

    static double Cell(int i, int j) => 1.0 / ((i + j) * (i + j + 1) / 2 + i + 1);

    static void Mul(int n, double[] v, double[] o)
    {
        for (int i = 0; i < n; i++)
        {
            double s = 0;
            for (int j = 0; j < n; j++)
                s += Cell(i, j) * v[j];
            o[i] = s;
        }
    }

    static void MulT(int n, double[] v, double[] o)
    {
        for (int i = 0; i < n; i++)
        {
            double s = 0;
            for (int j = 0; j < n; j++)
                s += Cell(j, i) * v[j];
            o[i] = s;
        }
    }

    static long Spectral()
    {
        int n = 1000;
        double[] u = new double[n], v = new double[n], t = new double[n];
        Array.Fill(u, 1.0);
        for (int i = 0; i < 10; i++)
        {
            Mul(n, u, t);
            MulT(n, t, v);
            Mul(n, v, t);
            MulT(n, t, u);
        }
        double a = 0, b = 0;
        for (int i = 0; i < n; i++)
        {
            a += u[i] * v[i];
            b += v[i] * v[i];
        }
        return (long)(Math.Sqrt(a / b) * 1e9);
    }

    static long Mandelbrot()
    {
        int n = 1000, inside = 0;
        for (int y = 0; y < n; y++)
        {
            double ci = 2.0 * y / n - 1.0;
            for (int x = 0; x < n; x++)
            {
                double cr = 2.0 * x / n - 1.5, zr = 0, zi = 0;
                int i = 0;
                while (i < 50 && zr * zr + zi * zi <= 4.0)
                {
                    double t = zr * zr - zi * zi + cr;
                    zi = 2.0 * zr * zi + ci;
                    zr = t;
                    i++;
                }
                if (i == 50)
                    inside++;
            }
        }
        return inside;
    }

    static int Place(int row, int n, bool[] c, bool[] l, bool[] r)
    {
        if (row == n)
            return 1;
        int total = 0;
        for (int k = 0; k < n; k++)
            if (!c[k] && !l[row + k] && !r[row - k + n])
            {
                c[k] = l[row + k] = r[row - k + n] = true;
                total += Place(row + 1, n, c, l, r);
                c[k] = l[row + k] = r[row - k + n] = false;
            }
        return total;
    }

    static long Queens() => Place(0, 12, new bool[12], new bool[24], new bool[25]);

    static void Qs(int[] a, int first, int last)
    {
        int lo = first, hi = last, p = a[(first + last) / 2];
        while (lo <= hi)
        {
            while (a[lo] < p)
                lo++;
            while (a[hi] > p)
                hi--;
            if (lo <= hi)
            {
                int t = a[lo];
                a[lo] = a[hi];
                a[hi] = t;
                lo++;
                hi--;
            }
        }
        if (first < hi)
            Qs(a, first, hi);
        if (lo < last)
            Qs(a, lo, last);
    }

    static long Quicksort()
    {
        int n = 1000000;
        var a = new int[n];
        int k = 1;
        for (int i = 0; i < n; i++)
        {
            k = Next(k);
            a[i] = k;
        }
        Qs(a, 0, n - 1);
        long s = 0;
        for (int i = 0; i < n; i += 1000)
            s += a[i];
        return s;
    }

    static long Levenshtein()
    {
        int n = 5000;
        int[] a = new int[n], b = new int[n], p = new int[n + 1], c = new int[n + 1];
        int k = 1;
        for (int i = 0; i < n; i++)
        {
            k = Next(k);
            a[i] = k % 26;
            k = Next(k);
            b[i] = k % 26;
        }
        for (int j = 0; j <= n; j++)
            p[j] = j;
        for (int i = 1; i <= n; i++)
        {
            c[0] = i;
            for (int j = 1; j <= n; j++)
            {
                int x = p[j - 1];
                if (a[i - 1] != b[j - 1])
                    x++;
                if (p[j] + 1 < x)
                    x = p[j] + 1;
                if (c[j - 1] + 1 < x)
                    x = c[j - 1] + 1;
                c[j] = x;
            }
            (p, c) = (c, p);
        }
        return p[n];
    }

    static long Crc()
    {
        uint[] t = new uint[256], d = new uint[1000000];
        for (int i = 0; i < 256; i++)
        {
            uint c = (uint)i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (c >> 1) ^ 3988292384u : c >> 1;
            t[i] = c;
        }
        for (int i = 0; i < d.Length; i++)
            d[i] = (uint)(i * 7 % 256);
        uint crc = 4294967295;
        for (int r = 0; r < 40; r++)
            for (int i = 0; i < d.Length; i++)
                crc = (crc >> 8) ^ t[(crc ^ d[i]) & 255];
        return crc;
    }

    static long Shapes()
    {
        var v = new List<IShape>();
        int k = 1;
        for (int i = 0; i < 1000; i++)
        {
            k = Next(k);
            double d = k % 10;
            v.Add(k % 3 == 0 ? new Square(d) : k % 3 == 1 ? new Circle(d) : new Triangle(d, 2));
        }
        double total = 0;
        for (int r = 0; r < 20000; r++)
        {
            double s = r % 4;
            foreach (var x in v)
                total += x.Area(s);
        }
        return (long)total;
    }

    static long Graph()
    {
        int n = 200000;
        var e = new List<List<int>>();
        for (int i = 0; i < n; i++)
            e.Add([]);
        int k = 1;
        for (int i = 0; i < n * 5; i++)
        {
            k = Next(k);
            e[i % n].Add(k % n);
        }
        long total = 0;
        for (int r = 0; r < 4; r++)
        {
            var d = new int[n];
            Array.Fill(d, -1);
            var q = new List<int> { r };
            d[r] = 0;
            for (int h = 0; h < q.Count; h++)
            {
                int x = q[h];
                foreach (int y in e[x])
                    if (d[y] < 0)
                    {
                        d[y] = d[x] + 1;
                        q.Add(y);
                    }
            }
            foreach (int x in d)
                total += x;
        }
        return total;
    }

    static long Words()
    {
        var m = new Dictionary<string, int>();
        int k = 1;
        for (int i = 0; i < 1000000; i++)
        {
            k = Next(k);
            string w = $"word{k % 5000}";
            m[w] = m.GetValueOrDefault(w) + 1;
        }
        int most = 0;
        for (int i = 0; i < 5000; i++)
        {
            int c = m[$"word{i}"];
            if (c > most)
                most = c;
        }
        return most;
    }

    static long Sort()
    {
        var sales = new List<Sale>();
        int k = 1;
        for (int i = 0; i < 500000; i++)
        {
            k = Next(k);
            sales.Add(new Sale(i, k % 100000));
        }
        sales.Sort((a, b) => a.Total != b.Total ? a.Total - b.Total : a.Id - b.Id);
        long result = 0;
        foreach (var sale in sales)
            result = (result * 31 + sale.Id) % 1000000007;
        return result;
    }

    static long Text()
    {
        var output = new StringBuilder();
        int k = 1;
        for (int i = 0; i < 200000; i++)
        {
            k = Next(k);
            output.Append(i).Append(";item ").Append(k % 1000).Append(';').Append(k).Append('\n');
        }
        long total = 0;
        foreach (string line in output.ToString().Split('\n'))
            if (line.Length > 0)
            {
                string[] fields = line.Split(';');
                total += (long)int.Parse(fields[0]) + fields[1].Length + int.Parse(fields[2]);
            }
        return total;
    }

    static long Apply(long[] v, Func<long, long> f)
    {
        long t = 0;
        foreach (long x in v)
            t += f(x);
        return t;
    }

    static long Closures()
    {
        var v = new long[10000];
        for (int i = 0; i < v.Length; i++)
            v[i] = i;
        long t = 0;
        for (int r = 0; r < 3000; r++)
        {
            long add = r;
            t += Apply(v, x => x % 7 + add);
        }
        return t;
    }

    static string? chosen;

    static void Run(string n, Func<long> f)
    {
        if (chosen is not null && chosen != n)
        {
            return;
        }
        double best = 1e9;
        long r = 0;
        for (int i = 0; i < 5; i++)
        {
            long a = Stopwatch.GetTimestamp();
            r = f();
            best = Math.Min(best, Stopwatch.GetElapsedTime(a).TotalMilliseconds);
        }
        Console.WriteLine($"{n} {best:F1} {r}");
    }

    static void Main(string[] args)
    {
        chosen = args.FirstOrDefault();
        Run("fib", Fib);
        Run("sieve", Sieve);
        Run("matrix", Matrix);
        Run("nbody", Nbody);
        Run("map", Map);
        Run("trees", Trees);
        Run("fannkuch", Fannkuch);
        Run("spectral", Spectral);
        Run("mandelbrot", Mandelbrot);
        Run("queens", Queens);
        Run("quicksort", Quicksort);
        Run("levenshtein", Levenshtein);
        Run("crc", Crc);
        Run("shapes", Shapes);
        Run("graph", Graph);
        Run("words", Words);
        Run("closures", Closures);
        Run("sort", Sort);
        Run("text", Text);
    }
}

sealed record Sale(int Id, int Total);

interface IShape
{
    double Area(double s);
}

sealed class Square(double side) : IShape
{
    public double Area(double s) => side * side * s;
}

sealed class Circle(double r) : IShape
{
    public double Area(double s) => 3.0 * r * r * s;
}

sealed class Triangle(double b, double h) : IShape
{
    public double Area(double s) => b * h * 0.5 * s;
}
