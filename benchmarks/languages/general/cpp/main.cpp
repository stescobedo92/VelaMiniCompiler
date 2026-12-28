#include <algorithm>
#include <charconv>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <memory>
#include <string>
#include <string_view>
#include <unordered_map>
#include <variant>
#include <vector>

using namespace std;

static int32_t nextk(int32_t k) {
    return (int32_t)((int64_t)k * 48271 % 2147483647);
}

struct Parser {
    const string& source;
    size_t position = 0;
    double total = 0;
    int items = 0;

    void value() {
        char c = source[position];
        if (c == '{') {
            position++;
            while (true) {
                text();
                position++;
                value();
                if (source[position++] == '}') {
                    return;
                }
            }
        } else if (c == '[') {
            position++;
            while (true) {
                value();
                if (source[position++] == ']') {
                    return;
                }
            }
        } else if (c == '"') {
            text();
        } else if (c == 't') {
            position += 4;
            items++;
        } else {
            number();
        }
    }

    void text() {
        position++;
        while (source[position] != '"') {
            position++;
            items++;
        }
        position++;
    }

    void number() {
        double number = 0;
        char c = source[position];
        while (c >= '0' && c <= '9') {
            number = number * 10 + (c - '0');
            c = source[++position];
        }
        if (c == '.') {
            double scale = 0.1;
            c = source[++position];
            while (c >= '0' && c <= '9') {
                number += (c - '0') * scale;
                scale *= 0.1;
                c = source[++position];
            }
        }
        total += number;
    }
};

static int64_t t_json() {
    string output = "[";
    int k = 1;
    for (int i = 0; i < 80000; i++) {
        k = nextk(k);
        if (i > 0) {
            output += ",";
        }
        output += "{\"id\":";
        output += to_string(i);
        output += ",\"name\":\"item ";
        output += to_string(k % 1000);
        output += "\",\"price\":";
        output += to_string(k % 500);
        output += ".25,\"tags\":[\"a\",\"bc\"],\"active\":true}";
    }
    output += "]";
    Parser parser{output};
    parser.value();
    return (int64_t)parser.total + parser.items;
}

static void heap_push(vector<int64_t>& heap, int64_t value) {
    heap.push_back(value);
    size_t i = heap.size() - 1;
    while (i > 0) {
        size_t parent = (i - 1) / 2;
        if (heap[parent] <= value) {
            break;
        }
        heap[i] = heap[parent];
        i = parent;
    }
    heap[i] = value;
}

static int64_t heap_pop(vector<int64_t>& heap) {
    int64_t top = heap[0];
    int64_t last = heap.back();
    heap.pop_back();
    size_t count = heap.size();
    if (count == 0) {
        return top;
    }
    size_t i = 0;
    while (true) {
        size_t child = 2 * i + 1;
        if (child >= count) {
            break;
        }
        if (child + 1 < count && heap[child + 1] < heap[child]) {
            child++;
        }
        if (heap[child] >= last) {
            break;
        }
        heap[i] = heap[child];
        i = child;
    }
    heap[i] = last;
    return top;
}

static int64_t t_dijkstra() {
    int n = 500;
    vector<int32_t> cost(n * n), distance(n * n, 2147483647);
    int k = 1;
    for (auto& c : cost) {
        k = nextk(k);
        c = k % 9 + 1;
    }
    vector<int64_t> heap;
    distance[0] = 0;
    heap_push(heap, 0);
    while (!heap.empty()) {
        int64_t entry = heap_pop(heap);
        int node = entry % 1048576, d = entry / 1048576;
        if (d > distance[node]) {
            continue;
        }
        int row = node / n, column = node % n;
        for (int side = 0; side < 4; side++) {
            int r = row, c = column;
            if (side == 0) {
                r--;
            } else if (side == 1) {
                r++;
            } else if (side == 2) {
                c--;
            } else {
                c++;
            }
            if (r >= 0 && r < n && c >= 0 && c < n) {
                int next = r * n + c, reached = d + cost[next];
                if (reached < distance[next]) {
                    distance[next] = reached;
                    heap_push(heap, (int64_t)reached * 1048576 + next);
                }
            }
        }
    }
    int64_t total = 0;
    for (int d : distance) {
        total += d;
    }
    return total;
}

static int64_t t_life() {
    int n = 256;
    vector<int32_t> cells(n * n), next(n * n);
    int k = 1;
    for (auto& c : cells) {
        k = nextk(k);
        c = k % 3 == 0;
    }
    for (int round = 0; round < 200; round++) {
        for (int r = 0; r < n; r++) {
            int up = (r + n - 1) % n * n, down = (r + 1) % n * n, row = r * n;
            for (int c = 0; c < n; c++) {
                int left = c == 0 ? n - 1 : c - 1, right = c == n - 1 ? 0 : c + 1;
                int near = cells[up + left] + cells[up + c] + cells[up + right] + cells[row + left] + cells[row + right] + cells[down + left] + cells[down + c] + cells[down + right];
                next[row + c] = near == 3 || (near == 2 && cells[row + c] == 1) ? 1 : 0;
            }
        }
        swap(cells, next);
    }
    int64_t alive = 0;
    for (int i = 0; i < n * n; i++) {
        alive += (int64_t)cells[i] * (i % 7 + 1);
    }
    return alive;
}

static int64_t t_lz() {
    int n = 1000000;
    vector<int32_t> data(n);
    int k = 1;
    for (int i = 0; i < n; i++) {
        k = nextk(k);
        data[i] = i < 64 || k % 16 == 0 ? k % 26 : data[i - 31 - k % 2];
    }
    vector<int32_t> head(65536, -1), tokens;
    int i = 0;
    while (i < n) {
        int length = 0, back = 0;
        if (i + 3 < n) {
            int hash = (data[i] * 1489 + data[i + 1] * 331 + data[i + 2] * 31) % 65536;
            int candidate = head[hash];
            head[hash] = i;
            if (candidate >= 0) {
                while (length < 255 && i + length < n && data[candidate + length] == data[i + length]) {
                    length++;
                }
                back = i - candidate;
            }
        }
        if (length >= 4) {
            tokens.push_back(back);
            tokens.push_back(length);
            i += length;
        } else {
            tokens.push_back(0);
            tokens.push_back(data[i]);
            i++;
        }
    }
    vector<int32_t> copy(n);
    int at = 0;
    for (size_t t = 0; t < tokens.size(); t += 2) {
        int back = tokens[t], length = tokens[t + 1];
        if (back == 0) {
            copy[at++] = length;
        } else {
            for (int j = 0; j < length; j++, at++) {
                copy[at] = copy[at - back];
            }
        }
    }
    int64_t check = 0;
    for (int value : copy) {
        check = (check * 31 + value) % 1000000007;
    }
    return check + (int64_t)tokens.size();
}

static int64_t t_vm() {
    vector<int32_t> code = {0, 0, 2, 0, 0, 0, 2, 1, 1, 1, 0, 1500000, 6, 0, 7, 36, 1, 0, 1, 1, 0, 3, 4, 0, 3, 0, 0, 1000003, 5, 0, 2, 0, 8, 38, 9, 0, 9, 0, 1, 1, 0, 1, 3, 0, 2, 1, 8, 8};
    vector<int32_t> stack(16), slots(4);
    int top = 0, at = 0;
    while (true) {
        int operation = code[at], argument = code[at + 1];
        at += 2;
        switch (operation) {
            case 0: stack[top++] = argument; break;
            case 1: stack[top++] = slots[argument]; break;
            case 2: slots[argument] = stack[--top]; break;
            case 3: top--; stack[top - 1] += stack[top]; break;
            case 4: top--; stack[top - 1] *= stack[top]; break;
            case 5: top--; stack[top - 1] %= stack[top]; break;
            case 6: top--; stack[top - 1] = stack[top - 1] < stack[top]; break;
            case 7:
                if (stack[--top] == 0) {
                    at = argument;
                }
                break;
            case 8: at = argument; break;
            default: return slots[0];
        }
    }
}

static int64_t t_bigint() {
    vector<int64_t> limbs = {1};
    for (int factor = 2; factor <= 5000; factor++) {
        int64_t carry = 0;
        for (auto& limb : limbs) {
            int64_t value = limb * factor + carry;
            limb = value % 1000000000;
            carry = value / 1000000000;
        }
        while (carry > 0) {
            limbs.push_back(carry % 1000000000);
            carry /= 1000000000;
        }
    }
    int64_t digits = 0;
    for (int64_t rest : limbs) {
        while (rest > 0) {
            digits += rest % 10;
            rest /= 10;
        }
    }
    return digits;
}

static uint32_t rotate_right(uint32_t x, int n) {
    return (x >> n) | (x << (32 - n));
}

static int64_t t_hash32() {
    vector<uint32_t> constants(64), state(8), w(64);
    int seed = 1;
    for (auto& c : constants) {
        c = seed = nextk(seed);
    }
    for (auto& s : state) {
        s = seed = nextk(seed);
    }
    for (int block = 0; block < 60000; block++) {
        for (int i = 0; i < 16; i++) {
            w[i] = (uint32_t)block * 2654435u + (uint32_t)i * 40503u;
        }
        for (int i = 16; i < 64; i++) {
            uint32_t s0 = rotate_right(w[i - 15], 7) ^ rotate_right(w[i - 15], 18) ^ (w[i - 15] >> 3);
            uint32_t s1 = rotate_right(w[i - 2], 17) ^ rotate_right(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint32_t a = state[0], b = state[1], c = state[2], d = state[3], e = state[4], f = state[5], g = state[6], h = state[7];
        for (int i = 0; i < 64; i++) {
            uint32_t s1 = rotate_right(e, 6) ^ rotate_right(e, 11) ^ rotate_right(e, 25);
            uint32_t choice = (e & f) ^ (~e & g);
            uint32_t t1 = h + s1 + choice + constants[i] + w[i];
            uint32_t s0 = rotate_right(a, 2) ^ rotate_right(a, 13) ^ rotate_right(a, 22);
            uint32_t majority = (a & b) ^ (a & c) ^ (b & c);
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
    uint32_t result = 0;
    for (uint32_t s : state) {
        result ^= s;
    }
    return result;
}

struct Edge {
    int32_t from, to, weight;
};

static int root_of(vector<int32_t>& parents, int x) {
    while (parents[x] != x) {
        parents[x] = parents[parents[x]];
        x = parents[x];
    }
    return x;
}

static int64_t t_kruskal() {
    int n = 100000, k = 1;
    vector<Edge> edges;
    for (int i = 0; i < 400000; i++) {
        k = nextk(k);
        int a = k % n;
        k = nextk(k);
        int b = k % n;
        k = nextk(k);
        edges.push_back({a, b, k % 1000000});
    }
    sort(edges.begin(), edges.end(), [](const Edge& a, const Edge& b) { return a.weight < b.weight; });
    vector<int32_t> parents(n);
    for (int i = 0; i < n; i++) {
        parents[i] = i;
    }
    int64_t total = 0;
    for (const Edge& edge : edges) {
        int a = root_of(parents, edge.from), b = root_of(parents, edge.to);
        if (a != b) {
            parents[a] = b;
            total += edge.weight;
        }
    }
    return total;
}

struct Tree {
    int32_t key;
    unique_ptr<Tree> left, right;

    explicit Tree(int32_t value) : key(value) {}
};

static int64_t t_bst() {
    int k = nextk(1);
    auto root = make_unique<Tree>(k);
    int64_t depth = 0;
    for (int i = 0; i < 200000; i++) {
        k = nextk(k);
        Tree* node = root.get();
        while (k != node->key) {
            depth++;
            auto& side = k < node->key ? node->left : node->right;
            if (!side) {
                side = make_unique<Tree>(k);
                break;
            }
            node = side.get();
        }
    }
    return depth;
}

static int64_t t_knapsack() {
    int capacity = 100000, k = 1;
    vector<int32_t> best(capacity + 1);
    for (int item = 0; item < 200; item++) {
        k = nextk(k);
        int weight = k % 5000 + 1;
        k = nextk(k);
        int value = k % 1000 + 1;
        for (int c = capacity; c >= weight; c--) {
            int taken = best[c - weight] + value;
            if (taken > best[c]) {
                best[c] = taken;
            }
        }
    }
    return best[capacity];
}

static int64_t t_lu() {
    int n = 450, k = 1;
    vector<double> a(n * n);
    for (auto& x : a) {
        k = nextk(k);
        x = (k % 1000) / 10.0 + 1.0;
    }
    double sum = 0;
    for (int c = 0; c < n; c++) {
        int pivot = c;
        for (int r = c + 1; r < n; r++) {
            if (abs(a[r * n + c]) > abs(a[pivot * n + c])) {
                pivot = r;
            }
        }
        if (pivot != c) {
            for (int j = 0; j < n; j++) {
                swap(a[c * n + j], a[pivot * n + j]);
            }
        }
        double diagonal = a[c * n + c];
        sum += abs(diagonal);
        for (int r = c + 1; r < n; r++) {
            double factor = a[r * n + c] / diagonal;
            for (int j = c; j < n; j++) {
                a[r * n + j] -= factor * a[c * n + j];
            }
        }
    }
    return (int64_t)(sum * 10.0);
}

struct Usage {
    string name;
    int order;
    int requests = 0;
    int64_t bytes = 0;
};

static vector<string_view> split(string_view text, char separator) {
    vector<string_view> parts;
    size_t start = 0;
    while (true) {
        size_t end = text.find(separator, start);
        if (end == string_view::npos) {
            parts.push_back(text.substr(start));
            return parts;
        }
        parts.push_back(text.substr(start, end - start));
        start = end + 1;
    }
}

static int64_t t_logs() {
    string output;
    int k = 1;
    for (int i = 0; i < 100000; i++) {
        k = nextk(k);
        output += "2026-01-02 user";
        output += to_string(k % 2000);
        output += " GET /page/";
        output += to_string(i % 50);
        output += " 200 ";
        output += to_string(k % 10000);
        output += "\n";
    }
    unordered_map<string, Usage> usages;
    for (string_view line : split(output, '\n')) {
        if (line.empty()) {
            continue;
        }
        auto fields = split(line, ' ');
        string name(fields[1]);
        auto found = usages.find(name);
        if (found == usages.end()) {
            found = usages.emplace(name, Usage{name, (int)usages.size()}).first;
        }
        int bytes = 0;
        from_chars(fields[5].data(), fields[5].data() + fields[5].size(), bytes);
        found->second.requests++;
        found->second.bytes += bytes;
    }
    vector<const Usage*> sorted;
    for (auto& [name, usage] : usages) {
        sorted.push_back(&usage);
    }
    sort(sorted.begin(), sorted.end(), [](const Usage* a, const Usage* b) {
        return a->bytes != b->bytes ? a->bytes > b->bytes : a->order < b->order;
    });
    int64_t result = 0;
    for (const Usage* usage : sorted) {
        result = (result * 31 + usage->bytes + usage->requests + (int64_t)usage->name.size()) % 1000000007;
    }
    return result;
}

static int64_t t_collatz() {
    int longest = 0, best = 0;
    for (int start = 1; start < 300000; start++) {
        int64_t n = start;
        int steps = 0;
        while (n != 1) {
            n = n % 2 == 0 ? n / 2 : 3 * n + 1;
            steps++;
        }
        if (steps > longest) {
            longest = steps;
            best = start;
        }
    }
    return (int64_t)best * 1000 + longest;
}

struct Add {};
struct Subtract {};
struct Average {};
using Token = variant<double, Add, Subtract, Average>;

static int64_t t_rpn() {
    vector<Token> tokens = {1.0};
    int k = 1;
    for (int i = 0; i < 200000; i++) {
        k = nextk(k);
        tokens.push_back((double)(k % 100));
        if (k % 4 == 0) {
            tokens.push_back(Add{});
        } else if (k % 4 == 1) {
            tokens.push_back(Subtract{});
        } else {
            tokens.push_back(Average{});
        }
    }
    vector<double> stack(8);
    double total = 0;
    for (int round = 0; round < 20; round++) {
        int top = 0;
        for (const Token& token : tokens) {
            switch (token.index()) {
                case 0: stack[top++] = *get_if<double>(&token); break;
                case 1: top--; stack[top - 1] += stack[top]; break;
                case 2: top--; stack[top - 1] -= stack[top]; break;
                default: top--; stack[top - 1] = (stack[top - 1] + stack[top]) * 0.5; break;
            }
        }
        total += stack[0];
    }
    return (int64_t)(total * 10.0);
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
    run("json", t_json);
    run("dijkstra", t_dijkstra);
    run("life", t_life);
    run("lz", t_lz);
    run("vm", t_vm);
    run("bigint", t_bigint);
    run("hash32", t_hash32);
    run("kruskal", t_kruskal);
    run("bst", t_bst);
    run("knapsack", t_knapsack);
    run("lu", t_lu);
    run("logs", t_logs);
    run("collatz", t_collatz);
    run("rpn", t_rpn);
}
