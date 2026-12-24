#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

using namespace std;

static int32_t nextk(int32_t k) {
    return (int32_t)((int64_t)k * 48271 % 2147483647);
}

static int fib(int n) {
    return n < 2 ? n : fib(n - 1) + fib(n - 2);
}

// clang computes fib(40) while it compiles unless the number comes from memory.
static volatile int fib_input = 40;

static int64_t t_fib() {
    return fib(fib_input);
}

static int64_t t_sieve() {
    int n = 20000000;
    vector<uint8_t> a(n + 1);
    int c = 0;
    for (int i = 2; i <= n; i++) {
        if (!a[i]) {
            c++;
            for (int64_t j = (int64_t)i * i; j <= n; j += i) {
                a[j] = 1;
            }
        }
    }
    return c;
}

static int64_t t_matrix() {
    int n = 512;
    vector<double> a(n * n), b(n * n), c(n * n);
    for (int i = 0; i < n * n; i++) {
        a[i] = i % 7;
        b[i] = i % 5;
    }
    for (int i = 0; i < n; i++) {
        for (int k = 0; k < n; k++) {
            double x = a[i * n + k];
            for (int j = 0; j < n; j++) {
                c[i * n + j] += x * b[k * n + j];
            }
        }
    }
    double s = 0;
    for (double x : c) {
        s += x;
    }
    return (int64_t)s;
}

struct Body {
    double x, y, z, vx, vy, vz, m;
};

static int64_t t_nbody() {
    vector<Body> b;
    for (int i = 0; i < 5; i++) {
        b.push_back({i * 1.5 + 1, i * 0.7, i * 0.3, 0.01 * i, 0.02 * i, 0.03, 1.0 + i});
    }
    for (int s = 0; s < 2000000; s++) {
        for (int i = 0; i < 5; i++) {
            Body& p = b[i];
            for (int j = i + 1; j < 5; j++) {
                Body& q = b[j];
                double dx = p.x - q.x, dy = p.y - q.y, dz = p.z - q.z;
                double d = dx * dx + dy * dy + dz * dz;
                double g = 0.001 / (d * sqrt(d));
                p.vx -= dx * q.m * g;
                p.vy -= dy * q.m * g;
                p.vz -= dz * q.m * g;
                q.vx += dx * p.m * g;
                q.vy += dy * p.m * g;
                q.vz += dz * p.m * g;
            }
        }
        for (Body& p : b) {
            p.x += 0.001 * p.vx;
            p.y += 0.001 * p.vy;
            p.z += 0.001 * p.vz;
        }
    }
    return (int64_t)(b[0].x * 1e6);
}

static int64_t t_map() {
    unordered_map<int, int> m;
    int k = 1;
    for (int i = 0; i < 2000000; i++) {
        k = (int)(((int64_t)k * 48271) % 2147483647);
        m[k] = i;
    }
    int64_t s = 0;
    k = 1;
    for (int i = 0; i < 2000000; i++) {
        k = (int)(((int64_t)k * 48271) % 2147483647);
        s += m[k];
    }
    return s;
}

struct Node {
    unique_ptr<Node> l, r;
};

static unique_ptr<Node> make(int d) {
    auto n = make_unique<Node>();
    if (d > 0) {
        n->l = make(d - 1);
        n->r = make(d - 1);
    }
    return n;
}

static int count(const Node* n) {
    return n->l ? 1 + count(n->l.get()) + count(n->r.get()) : 1;
}

static int64_t t_trees() {
    int64_t s = 0;
    for (int i = 0; i < 20; i++) {
        s += count(make(17).get());
    }
    return s;
}

static int64_t t_fannkuch() {
    const int n = 10;
    vector<int> p1(n), p(n), c(n);
    int checksum = 0, best = 0, index = 0, r = n;
    for (int i = 0; i < n; i++) {
        p1[i] = i;
    }
    for (;;) {
        while (r != 1) {
            c[r - 1] = r;
            r--;
        }
        for (int i = 0; i < n; i++) {
            p[i] = p1[i];
        }
        int flips = 0, k = p[0];
        while (k != 0) {
            int lo = 0, hi = k;
            while (lo < hi) {
                int t = p[lo];
                p[lo] = p[hi];
                p[hi] = t;
                lo++;
                hi--;
            }
            flips++;
            k = p[0];
        }
        if (flips > best) {
            best = flips;
        }
        if (index % 2 == 0) {
            checksum += flips;
        } else {
            checksum -= flips;
        }
        for (;;) {
            if (r == n) {
                return (int64_t)checksum * 1000 + best;
            }
            int first = p1[0];
            for (int i = 0; i < r; i++) {
                p1[i] = p1[i + 1];
            }
            p1[r] = first;
            c[r]--;
            if (c[r] > 0) {
                break;
            }
            r++;
        }
        index++;
    }
}

static double cell(int i, int j) {
    return 1.0 / (double)((i + j) * (i + j + 1) / 2 + i + 1);
}

static void mul(int n, const vector<double>& v, vector<double>& o) {
    for (int i = 0; i < n; i++) {
        double s = 0;
        for (int j = 0; j < n; j++) {
            s += cell(i, j) * v[j];
        }
        o[i] = s;
    }
}

static void mult(int n, const vector<double>& v, vector<double>& o) {
    for (int i = 0; i < n; i++) {
        double s = 0;
        for (int j = 0; j < n; j++) {
            s += cell(j, i) * v[j];
        }
        o[i] = s;
    }
}

static int64_t t_spectral() {
    int n = 1000;
    vector<double> u(n, 1.0), v(n), t(n);
    for (int i = 0; i < 10; i++) {
        mul(n, u, t);
        mult(n, t, v);
        mul(n, v, t);
        mult(n, t, u);
    }
    double a = 0, b = 0;
    for (int i = 0; i < n; i++) {
        a += u[i] * v[i];
        b += v[i] * v[i];
    }
    return (int64_t)(sqrt(a / b) * 1e9);
}

static int64_t t_mandelbrot() {
    int n = 1000, inside = 0;
    for (int y = 0; y < n; y++) {
        double ci = 2.0 * y / n - 1.0;
        for (int x = 0; x < n; x++) {
            double cr = 2.0 * x / n - 1.5, zr = 0, zi = 0;
            int i = 0;
            while (i < 50 && zr * zr + zi * zi <= 4.0) {
                double t = zr * zr - zi * zi + cr;
                zi = 2.0 * zr * zi + ci;
                zr = t;
                i++;
            }
            if (i == 50) {
                inside++;
            }
        }
    }
    return inside;
}

static int place(int row, int n, vector<uint8_t>& c, vector<uint8_t>& l, vector<uint8_t>& r) {
    if (row == n) {
        return 1;
    }
    int total = 0;
    for (int k = 0; k < n; k++) {
        if (!c[k] && !l[row + k] && !r[row - k + n]) {
            c[k] = l[row + k] = r[row - k + n] = 1;
            total += place(row + 1, n, c, l, r);
            c[k] = l[row + k] = r[row - k + n] = 0;
        }
    }
    return total;
}

static int64_t t_queens() {
    int n = 12;
    vector<uint8_t> c(n), l(2 * n), r(2 * n + 1);
    return place(0, n, c, l, r);
}

static void qs(vector<int>& a, int first, int last) {
    int lo = first, hi = last, p = a[(first + last) / 2];
    while (lo <= hi) {
        while (a[lo] < p) {
            lo++;
        }
        while (a[hi] > p) {
            hi--;
        }
        if (lo <= hi) {
            int t = a[lo];
            a[lo] = a[hi];
            a[hi] = t;
            lo++;
            hi--;
        }
    }
    if (first < hi) {
        qs(a, first, hi);
    }
    if (lo < last) {
        qs(a, lo, last);
    }
}

static int64_t t_quicksort() {
    int n = 1000000;
    vector<int> a(n);
    int k = 1;
    for (int i = 0; i < n; i++) {
        k = nextk(k);
        a[i] = k;
    }
    qs(a, 0, n - 1);
    int64_t s = 0;
    for (int i = 0; i < n; i += 1000) {
        s += a[i];
    }
    return s;
}

static int64_t t_levenshtein() {
    int n = 5000;
    vector<int> a(n), b(n), p(n + 1), c(n + 1);
    int k = 1;
    for (int i = 0; i < n; i++) {
        k = nextk(k);
        a[i] = k % 26;
        k = nextk(k);
        b[i] = k % 26;
    }
    for (int j = 0; j <= n; j++) {
        p[j] = j;
    }
    for (int i = 1; i <= n; i++) {
        c[0] = i;
        for (int j = 1; j <= n; j++) {
            int x = p[j - 1];
            if (a[i - 1] != b[j - 1]) {
                x++;
            }
            if (p[j] + 1 < x) {
                x = p[j] + 1;
            }
            if (c[j - 1] + 1 < x) {
                x = c[j - 1] + 1;
            }
            c[j] = x;
        }
        swap(p, c);
    }
    return p[n];
}

static int64_t t_crc() {
    vector<uint32_t> t(256), d(1000000);
    for (int i = 0; i < 256; i++) {
        uint32_t c = i;
        for (int k = 0; k < 8; k++) {
            c = (c & 1) ? (c >> 1) ^ 3988292384u : c >> 1;
        }
        t[i] = c;
    }
    for (size_t i = 0; i < d.size(); i++) {
        d[i] = (int)i * 7 % 256;
    }
    uint32_t crc = 4294967295u;
    for (int r = 0; r < 40; r++) {
        for (size_t i = 0; i < d.size(); i++) {
            crc = (crc >> 8) ^ t[(crc ^ d[i]) & 255];
        }
    }
    return crc;
}

struct Shape {
    virtual ~Shape() {}

    virtual double area(double s) const = 0;
};

struct Square : Shape {
    double side;

    Square(double s) : side(s) {}

    double area(double s) const override {
        return side * side * s;
    }
};

struct Circle : Shape {
    double r;

    Circle(double s) : r(s) {}

    double area(double s) const override {
        return 3.0 * r * r * s;
    }
};

struct Triangle : Shape {
    double b, h;

    Triangle(double w, double s) : b(w), h(s) {}

    double area(double s) const override {
        return b * h * 0.5 * s;
    }
};

static int64_t t_shapes() {
    vector<unique_ptr<Shape>> v;
    int k = 1;
    for (int i = 0; i < 1000; i++) {
        k = nextk(k);
        if (k % 3 == 0) {
            v.push_back(make_unique<Square>(k % 10));
        } else if (k % 3 == 1) {
            v.push_back(make_unique<Circle>(k % 10));
        } else {
            v.push_back(make_unique<Triangle>(k % 10, 2.0));
        }
    }
    double total = 0;
    for (int r = 0; r < 20000; r++) {
        double s = r % 4;
        for (auto& x : v) {
            total += x->area(s);
        }
    }
    return (int64_t)total;
}

static int64_t t_graph() {
    int n = 200000;
    vector<vector<int>> e(n);
    int k = 1;
    for (int i = 0; i < n * 5; i++) {
        k = nextk(k);
        e[i % n].push_back(k % n);
    }
    int64_t total = 0;
    for (int r = 0; r < 4; r++) {
        vector<int> d(n, -1), q;
        q.push_back(r);
        d[r] = 0;
        size_t h = 0;
        while (h < q.size()) {
            int x = q[h++];
            for (int y : e[x]) {
                if (d[y] < 0) {
                    d[y] = d[x] + 1;
                    q.push_back(y);
                }
            }
        }
        for (int x : d) {
            total += x;
        }
    }
    return total;
}

static int64_t t_words() {
    unordered_map<string, int> m;
    int k = 1;
    for (int i = 0; i < 1000000; i++) {
        k = nextk(k);
        m["word" + to_string(k % 5000)]++;
    }
    int most = 0;
    for (int i = 0; i < 5000; i++) {
        int c = m["word" + to_string(i)];
        if (c > most) {
            most = c;
        }
    }
    return most;
}

struct Sale {
    int id;
    int total;
};

static int64_t t_sort() {
    vector<Sale> sales;
    int k = 1;
    for (int i = 0; i < 500000; i++) {
        k = nextk(k);
        sales.push_back({i, k % 100000});
    }
    sort(sales.begin(), sales.end(), [](const Sale& a, const Sale& b) { return a.total != b.total ? a.total < b.total : a.id < b.id; });
    int64_t result = 0;
    for (const Sale& sale : sales) {
        result = (result * 31 + sale.id) % 1000000007;
    }
    return result;
}

static vector<string> split(const string& text, char separator) {
    vector<string> parts;
    size_t start = 0;
    for (size_t end = text.find(separator); end != string::npos; end = text.find(separator, start)) {
        parts.push_back(text.substr(start, end - start));
        start = end + 1;
    }
    parts.push_back(text.substr(start));
    return parts;
}

static int64_t t_text() {
    string output;
    int k = 1;
    for (int i = 0; i < 200000; i++) {
        k = nextk(k);
        output += to_string(i);
        output += ";item ";
        output += to_string(k % 1000);
        output += ';';
        output += to_string(k);
        output += '\n';
    }
    int64_t total = 0;
    for (const string& line : split(output, '\n')) {
        if (!line.empty()) {
            vector<string> fields = split(line, ';');
            total += (int64_t)stoi(fields[0]) + (int64_t)fields[1].size() + stoi(fields[2]);
        }
    }
    return total;
}

template <class F>
static int64_t apply_to(const vector<int64_t>& v, F f) {
    int64_t t = 0;
    for (int64_t x : v) {
        t += f(x);
    }
    return t;
}

static int64_t t_closures() {
    vector<int64_t> v(10000);
    for (size_t i = 0; i < v.size(); i++) {
        v[i] = i;
    }
    int64_t t = 0;
    for (int r = 0; r < 3000; r++) {
        int64_t add = r;
        t += apply_to(v, [=](int64_t x) { return x % 7 + add; });
    }
    return t;
}

static string chosen;

static void run(const char* n, int64_t (*f)()) {
    if (!chosen.empty() && chosen != n) {
        return;
    }
    double best = 1e9;
    int64_t r = 0;
    for (int i = 0; i < 5; i++) {
        auto a = chrono::steady_clock::now();
        r = f();
        best = min(best, chrono::duration<double, milli>(chrono::steady_clock::now() - a).count());
    }
    printf("%s %.1f %lld\n", n, best, (long long)r);
}

int main(int argc, char** argv) {
    chosen = argc > 1 ? argv[1] : "";
    run("fib", t_fib);
    run("sieve", t_sieve);
    run("matrix", t_matrix);
    run("nbody", t_nbody);
    run("map", t_map);
    run("trees", t_trees);
    run("fannkuch", t_fannkuch);
    run("spectral", t_spectral);
    run("mandelbrot", t_mandelbrot);
    run("queens", t_queens);
    run("quicksort", t_quicksort);
    run("levenshtein", t_levenshtein);
    run("crc", t_crc);
    run("shapes", t_shapes);
    run("graph", t_graph);
    run("words", t_words);
    run("closures", t_closures);
    run("sort", t_sort);
    run("text", t_text);
}
