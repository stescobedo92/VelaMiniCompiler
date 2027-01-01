using Vela.Backend.Semantics;
using Vela.Core.Source;
using Vela.Core.Syntax;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A value that <c>map.contains(key)</c> finds, which the reads that follow do not search again.</summary>
public sealed class FoundValueTests
{
    // Each program runs with keys that the map has and with others that it does not have. `a` is another name of the map `m`.
    private const string Header = """
        include vela.core.math as math;
        include vela.core.text as text;
        class Box(start: Int) {
            var map: HashMap<Int, Int> = HashMap<Int, Int>();
            var key: Int = start;
            var hits: Int = 0;
            seen: List<Int> = List<Int>();
            fn find(by: Int) -> Int {
                if self.map.contains(by) { self.hits += 1; self.seen.append(by); return self.map[by]; }
                return self.hits;
            }
            fn add(by: Int) -> Int { self.map[by] = self.map.get_or(by, 0) + 5; return 1; }
        }
        class Adder(map: HashMap<Int, Int>) {
            var rows: List<List<Int>> = [[1], [2]];
            fn append(by: Int) -> Void { map[by] = map.get_or(by, 0) + 90; }
            fn get_or(by: Int, other: Int) -> Int { self.append(by); return other; }
        }
        class Log(map: HashMap<Int, Int>) { rows: Adder = Adder(map); }
        class Good() { rows: List<Int> = List<Int>(); }
        struct Point {
            var x: Int;
            fn move() -> Int { self.x += 1; return self.x; }
        }
        record Pair { x: Int; y: Int; }
        record Far { k: Int; }
        enum Move { Stay, To(place: Int) }
        fn change(m: HashMap<Int, Int>, k: Int) -> Int { m[k] = m.get_or(k, 5) + 7; return k; }
        fn next(o: Box) -> Int { o.key += 1; return o.key; }
        enum Job { Stop, Run(work: Fn<(Int), Int>) }
        fn twice(x: Int) -> Int { return x * 2; }
        fn half(x: Int) -> Int { return x / 2; }
        fn same<T>(x: T) -> T { return x; }
        fn bump(o: Box, by: Int = next(o)) -> Int { return by * 2; }
        fn apply(twice: Fn<(Int), Int>, x: Int) -> Int { return twice(x); }
        async fn later(m: HashMap<Int, Int>, k: Int) -> Int { m[k] = 99; return 1; }

        """;

    [Theory]
    [InlineData("if m.contains(k) { s = m[k] + m[k]; }")]
    [InlineData("if m.contains(k) && m[k] > 15 { s = m[k]; }")]
    [InlineData("if (m.contains(k)) && start > 1 && m[k] > 15 { s = m[k]; }")]
    [InlineData("if !m.contains(k) || m[k] < 15 { s = 1; } else { s = m[k]; }")]
    [InlineData("if !m.contains(k) { return -1; } s = m[k]; s += m[k];")]
    [InlineData("for i in 0..4 { if !m.contains(i) { continue; } s += m[i]; }")]
    [InlineData("while m.contains(k) { s += m[k]; k += 1; }")]
    [InlineData("if !m.contains(k) { m[k] = start * 7; } s = m[k];")]
    [InlineData("if m.contains(k) { s = m[k]; } else { m.set(k, start * 7); } s += m[k];")]
    [InlineData("if !m.contains(k) { m.set(k, m.get_or(k, 3) + 4); } s = m[k];")]
    [InlineData("if !m.contains(k) { m[k] = m.get_or(k, 3) + 4; } s = m[k];")]
    [InlineData("if !m.contains(k) { m[k] = change(a, 3); } s = m[k];")]
    [InlineData("if m.contains(k + 1) { s = m[k + 1]; }")]
    [InlineData("if m.contains(xs[0]) { s = m[xs[0]]; }")]
    [InlineData("let rows = [[2, k]]; let names = HashMap<Int, List<Int>>(); names[3] = [k]; if m.contains(rows[0][1] + names[3][0] - k) { s = m[rows[0][1] + names[3][0] - k]; }")]
    [InlineData("let cells = Array<Int>(3); cells[1] = k; let grid = Array<List<Int>>(2); grid[1] = [k]; if m.contains(cells[1] + grid[1][0] - k) { s = m[cells[1] + grid[1][0] - k]; }")]
    [InlineData("if o.map.contains(o.key) { o.hits = 5; s = o.map[o.key]; }")]
    [InlineData("if s > 0 { s = 1; } else if m.contains(k) { s = m[k]; }")]
    [InlineData("if m.contains(k) { for i in 0..3 { s += m[k] * i; } }")]
    [InlineData("if m.contains(k) { xs.append(4); xs[0] = 7; s = twice(3) + m[k] + Pair(k, 1).y; }")]
    [InlineData("if m.contains(k) { s = m.get_or(k, 0) + m[k]; if m.contains(3) { s += m[k]; } }")]
    [InlineData("if m.contains(k) { s = if start > 1 { m[k] } else { -m[k] }; }")]
    [InlineData("if m.contains(k) { print(k); print(m[k]); print(m[k] + 1); }")]
    [InlineData("if m.contains(k) && a.contains(3) { s = m[k]; }")]
    [InlineData("if m.contains(k) { s = a.get_or(3, 1) + m[k]; }")]
    [InlineData("if m.contains(k) { o.seen.append(k); s = m[k]; }")]
    [InlineData("if m.contains(k) { let twice = twice(k); s = m[k] + twice; }")]
    [InlineData("if m.contains(k) { s = match k { case 1 => m[k], default => m[k] * 2 }; }")]
    [InlineData("if m.contains(k) { switch k { case 1 { s = m[k]; } default { s = m[k] * 2; } } }")]
    [InlineData("if m.contains(k) { let (u, v) = (3, 4); let Pair { x, y } = Pair(1, 2); s = m[k] + u + v + x + y; }")]
    [InlineData("if m.contains(k) { print(text.pad_left(text.from_int(k), 5)); print(math.max(k, 2)); s = m[k]; }")]
    [InlineData("let out = text.builder(); if m.contains(k) { out.append(text.from_int(m[k])); out.append_line(\"\"); out.append_int(m[k]); } print(out.to_text());")]
    [InlineData("if m.contains(k) { let ys = List<Int>(); ys.append(1); ys[0] = 4; s = m[k] + ys[0]; }")]
    [InlineData("if m.contains(k) { let ys = ([1, 2]); ys.append(3); s = m[k] + ys.count; }")]
    [InlineData("if m.contains(k) { let ys = Vector<Int>(); ys.append(3); s = m[k] + ys.count; }")]
    [InlineData("let g = Array<List<Int>>(2); g[1] = [1]; let h = HashMap<Int, List<Int>>(); h[0] = [2]; if m.contains(k) { g[1].append(1); h[0].append(1); s = m[k]; }")]
    [InlineData("let ys = Adder(a); if m.contains(k) { let ys = List<Int>(); ys.append(1); s = m[k]; } ys.append(k);")]
    [InlineData("if !m.contains(k) { let ys = List<Int>(); ys.append(1); m[k] = 5; ys.append(2); } s = m[k];")]
    [InlineData("if m.contains(k) { let out = text.builder(); out.append_int(m[k]); out.append_char(65); out.append_int(m[k]); print(out.to_text()); }")]
    [InlineData("if m.contains(k) { let q = Queue<Int>(); q.enqueue(k); s = m[k] + q.count; let e = HashSet<Int>(); e.add(k); s += m[k]; }")]
    [InlineData("if m.contains(k) { let p = HashMap<Int, Int>(); s = p.get_or(k, 3) + m[k]; let c = LruCache<Int, Int>(4); let d = OrderedMap<Int, Int>(); let r = RingBuffer<Int>(4); s += m[k] + c.count + d.count + r.count; }")]
    [InlineData("let adder = Adder(a); if m.contains(k) { adder.rows[0].append(3); adder.rows[1].append(4); s = m[k] + adder.rows[1].count; }")]
    [InlineData("if !m.contains(k) || !m.contains(k) { m[k] = 4; } s += m[k];")]
    [InlineData("if m.contains(k) && m.contains(k) { s = 1; } else { m[k] = 4; } s += m[k];")]
    [InlineData("if m.contains(k) && a.contains(k) && m.contains(k) { s = m[k]; } else { m.set(k, 4); } s += m[k];")]
    public void ReadsUseTheValueOfTheSearch(string body)
    {
        var code = GeneratedProgram.Generate(Program(body), optimize: true);
        Assert.Equal(0, Count(code, "m.Get(") + Count(code, "o.map.Get("));
        _ = GeneratedProgram.RunBothWays(Program(body));
    }

    // Each of these programs gives another result if the read after the change uses the first value.
    [Theory]
    [InlineData("if m.contains(k) { k += 1; s = m[k]; }")]
    [InlineData("if m.contains(k) { if start > 1 { k = 1; } s = m[k]; }")]
    [InlineData("if m.contains(k) { a[k] = 99; s = m[k]; }")]
    [InlineData("if m.contains(k) { m[k] += 1; s = m[k]; }")]
    [InlineData("if m.contains(k) { a.set(k, 99); s = m[k]; }")]
    [InlineData("if m.contains(k) { a.clear(); s = m[k]; }")]
    [InlineData("if m.contains(k) { if a.remove(k) { s = m[k]; } }")]
    [InlineData("if m.contains(k) { s = change(a, k); s += m[k]; }")]
    [InlineData("if m.contains(k) && change(a, k) > 0 { s = m[k]; }")]
    [InlineData("if m.contains(k) { let add = fn() -> Void { k += 1; }; add(); s = m[k]; }")]
    [InlineData("let add = fn() -> Int { k += 1; return k; }; if !m.contains(k) { m[k] = add(); } s = m[k];")]
    [InlineData("if !o.map.contains(o.key) { o.map[o.key] = next(o); } s = o.map[o.key];")]
    [InlineData("if o.map.contains(o.key) { s = next(o); s += o.map[o.key]; }")]
    [InlineData("if o.map.contains(o.key) { o.key = 2; s = o.map[o.key]; }")]
    [InlineData("if o.map.contains(o.key) { o.map = HashMap<Int, Int>(); s = o.map[o.key]; }")]
    [InlineData("if m.contains(xs[0]) { xs[0] = 2; s = m[xs[0]]; }")]
    [InlineData("if m.contains(xs.count) { xs.append(1); s = m[xs.count]; }")]
    [InlineData("if m.contains(xs.count) { xs.clear(); s = m[xs.count]; }")]
    [InlineData("if !m.contains(xs[0]) { m[xs[0]] = 5; } s = m[xs[0]];")]
    [InlineData("if !m.contains(m.count) { m[m.count] = 5; } s = m[m.count];")]
    [InlineData("if m.contains(k) { for i in 0..3 { s += m[k]; a[k] = s + i; } }")]
    [InlineData("if m.contains(k) { var i = 0; while i < 3 { s += m[k]; i += 1; k = 1; } }")]
    [InlineData("if m.contains(k) { for k in 1..4 { s = s * 7 + m[k]; } }")]
    [InlineData("if m.contains(k) { if start > 0 { let k = 3; s = m[k]; } }")]
    [InlineData("if !m.contains(k) { let k = 3; m[k] = 50; } s = m[k];")]
    [InlineData("if !m.contains(k) { if start > 4 { m[k] = 50; } } s = m[k];")]
    [InlineData("if !m.contains(k) { m[k] = 50; a.clear(); } s = m[k];")]
    [InlineData("if !m.contains(k) { a[2] = 50; } s = m[k];")]
    [InlineData("if m.contains(k) { try { s = 1 / (start - 1); } catch VelaRuntimeException error { k = 3; } s += m[k]; }")]
    [InlineData("if m.contains(k) || start > 3 { s = m[k]; }")]
    [InlineData("if !m.contains(k) && start > 4 { return -1; } s = m[k];")]
    [InlineData("if m.contains(k) { s = 1; } s += m[k];")]
    [InlineData("if m.contains(k) { s = n.get_or(k, 0) + n[k]; }")]
    [InlineData("if m.contains(k) { s = m[k + 1]; }")]
    [InlineData("let read = fn() -> Int { return m[k]; }; if m.contains(k) { a[k] = 99; s = read(); }")]
    [InlineData("if m.contains(k) { let read = fn() -> Int { return m[k]; }; a[k] = 99; s = read(); }")]
    [InlineData("if m.contains(k) { match move { case Move.To(place) { k = place; } default { } } s = m[k]; }")]
    [InlineData("if m.contains(k) { match move { case Move.To(k) { s = m[k]; } default { } } }")]
    [InlineData("if m.contains(k) { s = match move { case Move.To(k) => m[k], default => 1 }; }")]
    [InlineData("if m.contains(k) { switch start { case 1 { k = 3; } default { } } s = m[k]; }")]
    [InlineData("if m.contains(k) { let (k, z) = (3, 4); s = m[k] + z; }")]
    [InlineData("if m.contains(k) { let Pair { x, y } = Pair(1, 2); s = x + y; k = x; s += m[k]; }")]
    [InlineData("if m.contains(k) { let seen = m; seen[k] = 99; s = m[k]; }")]
    [InlineData("if m.contains(k) { for (k, v) in n { s = s * 7 + m[k] + v; } }")]
    [InlineData("if m.contains(k) { for (v, k) in n { s = s * 7 + m[k] + v; } }")]
    [InlineData("let far = Far(3); if m.contains(k) { let Far { k } = far; s = m[k]; }")]
    [InlineData("if m.contains(k) { try { s = 1 / (start - 1); } catch VelaRuntimeException k { s = 2; } s += m[k]; }")]
    [InlineData("let out = text.builder(); if m.contains(out.length) { out.append(\"a\"); s = m[out.length]; }")]
    [InlineData("let b = HashMap<Bool, Int>(); b[true] = 1; b[false] = 2; let ys = List<Int>(); if b.contains(ys.is_empty) { ys.append(1); s = b[ys.is_empty]; } if start > 9 { s = m[k]; }")]
    [InlineData("if m.contains(k) { defer a.clear(); s = m[k]; }")]
    [InlineData("let log = Log(a); let ys = Good(); if m.contains(k) { let ys = log; ys.rows.append(k); s = m[k]; } s += ys.rows.count;")]
    [InlineData("let ys = Adder(a); if !m.contains(k) { let ys = List<Int>(); ys.append(1); m[k] = 5; } ys.append(k); s = m[k];")]
    [InlineData("let ys = Adder(a); if m.contains(k) { s = 1; } else { let ys = [1]; ys.append(1); m.set(k, 5); } ys.append(k); s += m[k];")]
    [InlineData("let ys = Adder(a); if !m.contains(k) { let ys = text.builder(); ys.append_int(1); m[k] = 5; } while s < 1 { ys.append(k); s = m[k]; }")]
    [InlineData("let ys = Adder(a); if !m.contains(k) { let ys = HashMap<Int, Int>(); print(ys.get_or(k, 1)); m[k] = 5; } print(ys.get_or(k, 1)); s = m[k];")]
    [InlineData("let List = fn() -> Adder { return Adder(a); }; if !m.contains(k) { let ys = List(); m[k] = 5; ys.append(k); } s = m[k];")]
    [InlineData("let ys = Adder(a); if m.contains(k) { if start > 0 { let ys = List<Int>(); ys.append(1); } ys.append(k); s = m[k]; }")]
    [InlineData("let adders = [Adder(a)]; if m.contains(k) { let ys = adders[0]; if start > 0 { let ys = List<Int>(); ys.append(1); } ys.append(k); s = m[k]; }")]
    [InlineData("let adders = [Adder(a)]; if m.contains(k) { let ys = List<Int>(); for ys in adders { ys.append(k); } s = m[k] + ys.count; }")]
    [InlineData("let adders = [Adder(a)]; if m.contains(k) { let ys = List<Int>(); if start > 0 { let ys = adders[0]; ys.append(k); } s = m[k] + ys.count; }")]
    [InlineData("let adders = [Adder(a)]; if m.contains(k) { let ys = List<Int>(); if start > 0 { let (ys, z) = (adders[0], 1); ys.append(k); s = z; } s += m[k] + ys.count; }")]
    [InlineData("if m.contains(k) { let p = a; p[k] = 70; s = m[k]; }")]
    [InlineData("let adders = [Adder(a)]; if m.contains(k) { let ys = adders; ys[0].append(k); s = m[k]; }")]
    [InlineData("if !m.contains(k) { m[k] = 5; s = m[k]; a.clear(); }")]
    [InlineData("if o.map.contains(o.key) { s = bump(o); s += o.map[o.key]; }")]
    [InlineData("if o.map.contains(k) { let xs = o; s = xs.add(k); s += o.map[k]; }")]
    public void AChangeSearchesAgain(string body)
    {
        var code = GeneratedProgram.Generate(Program(body), optimize: true);
        Assert.Equal(1, Count(code, "m.Get(") + Count(code, "o.map.Get(") + Count(code, "n.Get("));
        _ = GeneratedProgram.RunBothWays(Program(body));
    }

    // Each read of a struct is another copy, the value of an assignment can run before its place, the values of the cases can
    // run code, and some names never mean the variable that has them.
    [Theory]
    [InlineData("if points.contains(k) { s = points[k].plus(points[k].move()); s = s * 100 + points[k].move(); }")]
    [InlineData("if !points.contains(k) { points[k] = Place(3); } s = points[k].plus(points[k].move());")]
    [InlineData("if pairs.contains(k) { let (p, i) = pairs[k]; let (q, j) = pairs[k]; s = p.move() * 100 + q.move() + i + j; }")]
    [InlineData("if m.contains(k) { row[m[k] % 4].x = change(m, k); }")]
    [InlineData("if m.contains(k) { row[m[k] % 4].x += change(m, k); }")]
    [InlineData("if m.contains(k) { row[1].x = change(m, k) + m[k]; }")]
    [InlineData("if lists.contains(k) { lists[k][0].x = renew(lists, k); s = lists[k][0].x; }")]
    [InlineData("if m.contains(k) { switch color { case paint(m, k, Color.Green).color { s = 1; } case Color.Red { s = m[k]; } default { s = m[k] * 2; } } }")]
    [InlineData("if m.contains(k) { match color { case (paint(m, k, Color.Green)).color { s = 1; } case Color.Red { s = m[k]; } default { s = m[k] * 2; } } }")]
    [InlineData("if m.contains(k) { match color { case (paint(m, k, Color.Green)).color { s = 1; } default { s = 2; } } s += m[k]; }")]
    [InlineData("let green = Shade(Color.Green); if shades.contains(k) { switch color { case (shades[k] = green).color { s = 1; } default { if shades[k].color == Color.Green { s = 2; } } } }")]
    [InlineData("let green = Shade(Color.Green); if shades.contains(k) { match color { case (shades[k] = green).color { s = 1; } default { if shades[k].color == Color.Green { s = 2; } } } }")]
    [InlineData("var key = k; let greens = [Shade(Color.Green), Shade(Color.Green), Shade(Color.Green)]; if m.contains(key) { switch color { case greens[(key = 2)].color { s = 1; } default { s = m[key]; } } }")]
    [InlineData("s = Keeper(m).work(k);")]
    [InlineData("let any: Any = fn(x: Int) -> Int { m[x] = 99; return 1; }; let twice = unbox<Fn<(Int), Int>>(any); if m.contains(k) { s = twice(k); s += m[k]; }")]
    public void TheValueIsTheOneOfItsPlaceInTheProgram(string body) => _ = GeneratedProgram.RunBothWays(Header + $$"""
        struct Place { var x: Int; fn move() -> Int { self.x += 1; return self.x; } fn plus(n: Int) -> Int { return self.x * 10 + n; } }
        enum Color { Red, Green, Blue }
        record Shade { color: Color; }
        class Keeper(m: HashMap<Int, Int>) {
            fn append(k: Int) -> Int { m[k] = m.get_or(k, 0) + 100; return k; }
            fn work(k: Int) -> Int { var s = 0; if m.contains(k) { let self = [1]; s = m[k]; s += self.append(k); s += m[k]; } return s; }
        }
        fn unbox(x: Any) -> Int { return 1; }
        fn paint(m: HashMap<Int, Int>, k: Int, color: Color) -> Shade { m[k] = m[k] + 100; return Shade(color); }
        fn renew(lists: HashMap<Int, List<Place>>, k: Int) -> Int { lists[k] = [Place(50)]; return 8; }
        fn work(m: HashMap<Int, Int>, points: HashMap<Int, Place>, pairs: HashMap<Int, (Place, Int)>, lists: HashMap<Int, List<Place>>, shades: HashMap<Int, Shade>, row: List<Place>, color: Color, k: Int) -> Int {
            var s = 0;
            {{body}}
            return s;
        }
        fn main() -> Void {
            for k in 0..3 {
                let m = HashMap<Int, Int>();
                let points = HashMap<Int, Place>();
                let pairs = HashMap<Int, (Place, Int)>();
                let lists = HashMap<Int, List<Place>>();
                let shades = HashMap<Int, Shade>();
                let row = [Place(1), Place(2), Place(3), Place(4)];
                for i in 1..3 { m[i] = i * 5; points[i] = Place(i); pairs[i] = (Place(i), i); lists[i] = [Place(i)]; shades[i] = Shade(Color.Blue); }
                print(work(m, points, pairs, lists, shades, row, Color.Red, k));
                for place in row { print(place.x); }
                for i in 0..3 { print(m.get_or(i, -1)); if points.contains(i) { print(points[i].x); } if lists.contains(i) { print(lists[i][0].x); } }
            }
        }
        """);

    // Reading a cache moves the entry to the end of those that it removes, so it counts how many times the program reads it.
    [Theory]
    [InlineData("if m.contains(c[1]) { s = c[2] * 10 + m[c[1]]; }")]
    [InlineData("if m.contains(c[1]) { s = c[2]; s += m[c[1]]; c[3] = 9; s += c[1]; }")]
    [InlineData("if !m.contains(c[1]) { return 5; } s = c[2]; s = s * 10 + m[c[1]];")]
    [InlineData("if !m.contains(c[1]) { m[c[1]] = 4; } s = c[2]; s = s * 10 + m[c[1]];")]
    [InlineData("while m.contains(c[1] + s) { s += c[2]; s += m[c[1] + s - 8]; }")]
    [InlineData("if m.contains(o.old[1]) { s = c[2]; s = s * 10 + m[o.old[1]]; }")]
    [InlineData("let caches = [c]; if m.contains(caches[0][1]) { s = c[2]; s = s * 10 + m[caches[0][1]]; }")]
    [InlineData("let rows = [1, 2, 3, 4, 5, 6, 7, 7]; if m.contains(rows[c[1]]) { s = c[2]; s = s * 10 + m[rows[c[1]]]; }")]
    [InlineData("m[c[1]] = m.get_or(c[1], 0) + c[2];")]
    [InlineData("m.set(c[1], m.get_or(c[1], 0) + c[2]);")]
    [InlineData("if m.contains(c[1]) { m[c[1]] += c[2]; } else { m[c[1]] = c[2]; }")]
    public void EachReadOfACacheCounts(string body) => _ = GeneratedProgram.RunBothWays($$"""
        class Old(cache: LruCache<Int, Int>) { old: LruCache<Int, Int> = cache; }
        fn work(m: HashMap<Int, Int>, c: LruCache<Int, Int>, o: Old) -> Int {
            var s = 0;
            {{body}}
            return s;
        }
        fn main() -> Void {
            for k in 0..2 {
                let m = HashMap<Int, Int>();
                if k == 0 { m[7] = 1; }
                let c = LruCache<Int, Int>(2);
                c[1] = 7;
                c[2] = 8;
                print(work(m, c, Old(c)));
                c[4] = 9;
                for i in 1..5 { print(c.contains(i)); }
                print(m.get_or(7, -1));
            }
        }
        """);

    // Other modules can wait, or call a function of the program.
    [Theory]
    [InlineData("math.max(k, 2)", 0)]
    [InlineData("concurrent.create()", 1)]
    public void OnlyTheFunctionsOfTextAndMathKeepTheValue(string call, int isSearchedAgain)
    {
        var source = "include vela.concurrent as concurrent;\n" + Program($"if m.contains(k) {{ let _other = {call}; s = m[k]; }}");
        Assert.Equal(isSearchedAgain, Count(GeneratedProgram.Generate(source, optimize: true), "m.Get("));
    }

    [Theory]
    [InlineData("if !m.contains(k) { s = m[k]; m[k] = 5; } s += m[k];")]
    [InlineData("if !m.contains(k) { m[k] = m[k] + 5; } s += m[k];")]
    public void AReadBeforeTheValueExistsFails(string body)
    {
        Assert.Equal(1, Count(GeneratedProgram.Generate(Program(body), optimize: true), "m.Get("));
        _ = GeneratedProgram.RunBothWays(Program(body));
    }

    // The variable of each program has the name of a short function, of a record or of a number type, and changes the map.
    [Theory]
    [InlineData("let twice = fn(x: Int) -> Int { a[k] = 90 + x; return x; };", "twice")]
    [InlineData("let Pair = fn(x: Int) -> Int { a[k] = 90 + x; return x; };", "Pair")]
    [InlineData("let Long = fn(x: Int) -> Int { a[k] = 90 + x; return x; };", "Long")]
    [InlineData("let print = fn(x: Int) -> Int { a[k] = 90 + x; return x; };", "print")]
    [InlineData("let other = fn(x: Int) -> Int { a[k] = 90 + x; return x; }; let twice = other;", "twice")]
    [InlineData("let other = fn(x: Int) -> Int { a[k] = 90 + x; return x; }; let twice = same(other);", "twice")]
    [InlineData("let (twice, _) = (fn(x: Int) -> Int { a[k] = 90 + x; return x; }, 1);", "twice")]
    public void AVariableHidesTheFunctionWithItsName(string variable, string name)
    {
        foreach (var body in (string[])
        [
            $"{variable} if m.contains(k) {{ s = {name}(3); s += m[k]; }}",
            $"if m.contains(k) {{ {variable} s = {name}(3); s += m[k]; }}",
            $"if !m.contains(k) {{ m[k] = 1; {variable} s = {name}(3); }} s += m[k];",
            $"{variable} m.set(k, m.get_or(k, 0) + {name}(3));",
            $"{variable} m[k] = m.get_or(k, 0) + {name}(3);",
            $"{variable} if m.contains(k) {{ m[k] += {name}(3); }} else {{ m[k] = {name}(3); }}",
            $"{variable} let job = Job.Run({name}); if m.contains(k) {{ s = match job {{ case Job.Run(half) => half(3) + m[k], default => 0 }}; }}"
        ])
        {
            _ = GeneratedProgram.RunBothWays(Program(body));
        }
    }

    [Theory]
    [InlineData("return twice(3) + m[1];")]
    [InlineData("return apply(twice, 3) + m[1];")]
    [InlineData("m[1] = m.get_or(1, 0) + twice(3); return m[1];")]
    [InlineData("m.set(1, m.get_or(1, 0) + apply(twice, 3)); return m[1];")]
    [InlineData("var s = 0; for half in [twice] { if m.contains(1) { s = half(3); s += m[1]; } } return s;")]
    [InlineData("let run = fn(half: Fn<(Int), Int>) -> Int { if m.contains(1) { return half(3) + m[1]; } return 0; }; return run(twice);")]
    [InlineData("let job = Job.Run(twice); match job { case Job.Run(half) { m[1] = m.get_or(1, 0) + half(3); } default { } } return m[1];")]
    public void AParameterHidesTheFunctionWithItsName(string body)
    {
        var output = GeneratedProgram.RunBothWays(Header + $$"""
            fn total(m: HashMap<Int, Int>, twice: Fn<(Int), Int>) -> Int {
                if !m.contains(1) { return 0; }
                {{body}}
            }
            fn main() -> Void {
                let m = HashMap<Int, Int>();
                m[1] = 1;
                print(total(m, fn(x: Int) -> Int { m[1] = 1000; return x; }));
                try { print(total(m, fn(x: Int) -> Int { let gone = m.remove(1); return if gone { x } else { 0 }; })); } catch VelaRuntimeException error { print(error.message); }
                print(twice(2));
            }
            """);
        Assert.EndsWith("4", output.Trim(), StringComparison.Ordinal);
    }

    // The methods of a class see the parameters of its constructor.
    [Theory]
    [InlineData("Fn<(Int), Int>", "", "twice")]
    [InlineData("Fn<(Int), Int>", "", "Pair")]
    [InlineData("Fn<(Int), Int>", "", "Long")]
    [InlineData("Fn<(Int), Int>", "", "print")]
    [InlineData("Fn<(Int), Fn<(Int), Int>>", "let twice = half(1);", "half")]
    public void AParameterOfTheConstructorHidesTheFunctionWithItsName(string type, string variable, string name)
    {
        var called = variable.Length > 0 ? "twice" : name;
        var change = "fn(x: Int) -> Int { if x > 3 { m[7] = 100; } else { m[7] = m.get_or(7, 0) + 50; } return x; }";
        var output = GeneratedProgram.RunBothWays(Header + $$"""
            class Counter(m: HashMap<Int, Int>, {{name}}: {{type}}) {
                fn read(key: Int) -> Int { if m.contains(key) { {{variable}} let extra = {{called}}(4); return m[key] + extra; } return 0; }
                fn set(key: Int) -> Int { {{variable}} m.set(key, m.get_or(key, 0) + {{called}}(3)); return m[key]; }
                fn add(key: Int) -> Int { {{variable}} m[key] = m.get_or(key, 0) + {{called}}(3); return m[key]; }
                fn choose(key: Int) -> Int { {{variable}} if m.contains(key) { m[key] += {{called}}(3); } else { m[key] = {{called}}(3); } return m[key]; }
            }
            fn main() -> Void {
                let m = HashMap<Int, Int>();
                m[7] = 1;
                let counter = Counter(m, {{(variable.Length > 0 ? $"fn(y: Int) -> Fn<(Int), Int> {{ return {change}; }}" : change)}});
                print($"{counter.read(7)} {counter.set(7)} {counter.add(7)} {counter.choose(7)}");
            }
            """);
        Assert.Equal("104 103 106 109", output.Trim());
    }

    // The code of a default value is written again in each call, with the types of that call.
    [Fact]
    public void ADefaultValueHasTheTypesOfEachCall()
    {
        var output = GeneratedProgram.RunBothWays("""
            class Box<T>(map: HashMap<Int, T>) { public var values: HashMap<Int, T> = map; }
            fn read<T>(box: Box<T>, key: Int, other: T, find: Fn<(Int), T> = fn(x: Int) -> T {
                if box.values.contains(x) { return box.values[x]; }
                return other;
            }) -> T { return find(key); }
            fn add<T: Numeric>(box: Box<T>, key: Int, amount: T, change: Fn<(Int), Void> = fn(x: Int) -> Void {
                if box.values.contains(x) { box.values[x] += amount; } else { box.values[x] = amount; }
            }) -> Void { change(key); }
            fn main() -> Void {
                let texts = HashMap<Int, Text>();
                texts[1] = "abc";
                let longs = Box<Long>(HashMap<Int, Long>());
                let sizes = Box<Int>(HashMap<Int, Int>());
                for i in 0..2 { add<Long>(longs, 1, 3L); add<Int>(sizes, 1, 4); }
                print($"{read<Text>(Box<Text>(texts), 1, "none")} {read<Int>(sizes, 1, 0)} {read<Int>(sizes, 2, 3)} {longs.values[1]}");
            }
            """);
        Assert.Equal("abc 8 3 6", output.Trim());
    }

    // The emitter does not know the names of a default value, which is code of another function.
    [Fact]
    public void ADefaultValueKeepsItsSearches()
    {
        const string Source = """
            fn run(m: HashMap<Int, Int>, k: Int, work: Fn<(), Int> = fn() -> Int { if !m.contains(k) { m[k] = 50; } return m[k]; }) -> Int { return work(); }
            fn main() -> Void { let m = HashMap<Int, Int>(); m[2] = 7; print(run(m, 2) * 10000 + run(m, 1) * 100 + m[1]); }
            """;
        Assert.DoesNotContain("TryFind(", GeneratedProgram.Generate(Source, optimize: true), StringComparison.Ordinal);
        Assert.Equal("75050", GeneratedProgram.RunBothWays(Source).Trim());
    }

    [Fact]
    public void AFunctionThatWaitsCanChangeTheMap()
    {
        var source = "include vela.concurrent as concurrent;\n" + Header + """
            async fn work(m: HashMap<Int, Int>, a: HashMap<Int, Int>, k: Int) -> Int {
                if m.contains(k) { let x = await later(a, k); return m[k] + x; }
                return 0;
            }
            async fn started(m: HashMap<Int, Int>, a: HashMap<Int, Int>, k: Int) -> Int {
                let ready = Channel<Int>(1);
                let task = other(ready, a, k);
                await ready.send_async(1, concurrent.create());
                if m.contains(k) { let x = await task; return m[k] + x; }
                return 0;
            }
            enum Side { Left, Right }
            record Turn { side: Side; }
            async fn chosen(task: Future<Turn>, m: HashMap<Int, Int>, k: Int) -> Int {
                if m.contains(k) { switch Side.Left { case (await task).side { return 0; } default { return m[k]; } } }
                return 0;
            }
            async fn other(ready: Channel<Int>, m: HashMap<Int, Int>, k: Int) -> Int { let x = await ready.receive_async(concurrent.create()); m[k] = 199; return 1; }
            async fn main() -> Void {
                let m = HashMap<Int, Int>();
                m[1] = 5;
                print(await work(m, m, 1));
            }
            """;
        Assert.Equal(3, Count(GeneratedProgram.Generate(source, optimize: true), "m.Get("));
        Assert.Equal("100", GeneratedProgram.RunBothWays(source).Trim());
    }

    // Both searches would give the variable of the value that goes into the map, and only one of them would receive it.
    [Theory]
    [InlineData("if !m.contains(k) || !m.contains(k) { m[k] = 4; } s += m[k];")]
    [InlineData("if m.contains(k) && m.contains(k) { s = m[k]; } else { m[k] = 4; } s += m[k];")]
    public void TwoSearchesOfAKeyDoNotShareItsInsertion(string body) =>
        Assert.Equal(1, Count(GeneratedProgram.Generate(Program(body), optimize: true), "m.TryFind("));

    // Each search follows the statements after it, and they use a field whose uses have a message.
    [Fact]
    public void TheTypeOfAFieldIsSearchedOnce()
    {
        var searches = string.Concat(Enumerable.Range(0, 60).Select(static index => $"if !m.contains({index}) {{ return 0; }} "));
        var uses = string.Concat(Enumerable.Repeat("o.rows.append(1); ", 60));
        AssertTheOptimizerUsesLittleMemory(new SourceText($$"""
            class Old() { @deprecated("use other") rows: List<Int> = List<Int>(); }
            {{string.Concat(Enumerable.Range(0, 40).Select(index => $"fn work{index}(m: HashMap<Int, Int>, o: Old) -> Int {{ {searches} {uses} return m[0]; }}\n"))}}
            fn main() -> Void { print(work0(HashMap<Int, Int>(), Old())); }
            """, "program.vela"), times: 8);
    }

    // A copy of a large value costs more than the search that it saves when the program seldom reads it. A struct is never kept,
    // because its methods can change the copy.
    [Theory]
    [InlineData("Int", true)]
    [InlineData("Text", true)]
    [InlineData("Box", true)]
    [InlineData("Decimal", true)]
    [InlineData("Option<Long>", true)]
    [InlineData("Option<Small>", false)]
    [InlineData("Small", false)]
    [InlineData("(Small, Int)", false)]
    [InlineData("Shape", true)]
    [InlineData("(Long, Long, Long, Long)", true)]
    [InlineData("(Long, Long, Long, Long, Long)", false)]
    [InlineData("Large", false)]
    [InlineData("Outer", false)]
    [InlineData("Option<Large>", false)]
    [InlineData("Wide", false)]
    [InlineData("Shell", false)]
    [InlineData("Case", true)]
    [InlineData("T", false)]
    [InlineData("(T, T)", false)]
    [InlineData("(Large, Large)", false)]
    public void OnlyASmallValueIsKept(string type, bool isKept)
    {
        var code = GeneratedProgram.Generate($$"""
            class Box() { var n: Int = 1; }
            struct Small { a: Long; b: Double; c: Text; }
            struct Large { a: Long; b: Long; c: Long; d: Long; e: Long; }
            struct Outer { a: Small; b: Small; }
            enum Shape { Dot, Circle(radius: Double), Square(side: Double), Line(length: Double), Name(text: Text) }
            enum Wide { None, All(a: Double, b: Double, c: Double, d: Double) }
            enum Shell { None, Full(large: Large) }
            enum Case { None, Full(small: Small) }
            fn find<T>(m: HashMap<Int, {{type}}>, other: {{type}}) -> {{type}} { if m.contains(1) { return m[1]; } return other; }
            fn main() -> Void { print(1); }
            """, optimize: true);
        Assert.Equal(isKept ? 1 : 0, Count(code, "m.TryFind("));
        Assert.Equal(isKept ? 0 : 1, Count(code, "m.Contains("));
    }

    // Every use of a field or of a constant has its own message, also when the generated code uses it once.
    [Theory]
    [InlineData("if o.map.contains(1) { print(o.map[1]); }")]
    [InlineData("if o.map.contains(1) { print(1); }")]
    [InlineData("while o.map.contains(o.key) { print(o.map[o.key]); }")]
    [InlineData("if !o.map.contains(o.key) { o.map[o.key] = 1; } print(o.map[o.key]);")]
    [InlineData("if o.map.contains(o.key) { o.map[o.key] += 1; } else { o.map[o.key] = 1; }")]
    [InlineData("if m.contains(o.key) { m[o.key] += 1; } else { m[o.key] = 1; }")]
    [InlineData("if m.contains(1) { m[1] += o.key; } else { m[1] = o.key; }")]
    [InlineData("o.map.set(o.key, o.map.get_or(o.key, 0) + 1);")]
    [InlineData("o.map[o.key] = o.map.get_or(o.key, 0) + o.key;")]
    [InlineData("m.set(1, m.get_or(1, 0) + (2147483647 + 1));")]
    [InlineData("if m.contains(2147483647 + 1) { print(m[2147483647 + 1]); }")]
    [InlineData("if p.secret.contains(1) { print(p.secret[1]); }")]
    [InlineData("if p.secret.contains(1) { p.secret[1] += 1; } else { p.secret[1] = 1; }")]
    [InlineData("p.secret.set(1, p.secret.get_or(1, 0) + 1);")]
    [InlineData("if m.contains(names) { print(m[names]); }")]
    [InlineData("if m.contains(lost) { m[lost] += 1; } else { m[lost] = 1; }")]
    [InlineData("m.set(1, m.get_or(1, 0) + lost);")]
    [InlineData("m[1] = m.get_or(1, 0) + lost;")]
    [InlineData("m[1] += lost;")]
    [InlineData("m.set(1, m.get_or(1, 9999999999) + 1);")]
    [InlineData("m[1] = m.get_or(1, 9999999999) + 1;")]
    [InlineData("print(count(m, 1));")]
    public void TheOptimizerReportsTheSame(string body)
    {
        var source = new SourceText($$"""
            class Old() {
                @deprecated("use other")
                map: HashMap<Int, Int> = HashMap<Int, Int>();
                @deprecated("use other")
                key: Int = 1;
            }
            fn count<T>(m: HashMap<T, Int>, key: T) -> Int { {{(body.Contains("count(", StringComparison.Ordinal) ? """
                if m.contains(key) { m[key] += 1; } else { m[key] = 1; }
                m.set(key, m.get_or(key, 0) + 1);
                m[key] = m.get_or(key, 0) + 1;
                if m.contains(key) { print(m[key]); }
                """ : "")}} return m.count; }
            class Private() { private secret: HashMap<Int, Int> = HashMap<Int, Int>(); }
            fn main() -> Void {
                let m = HashMap<Int, Int>();
                let names = ["a"];
                let o = Old();
                let p = Private();
                {{body}}
                print(m.count + names.count);
                print(o == o);
                print(p == p);
            }
            """, "program.vela");
        var expected = Messages(optimize: false);
        Assert.NotEmpty(expected);
        Assert.DoesNotContain(expected, static message => message.Contains(" P0", StringComparison.Ordinal));
        Assert.Equal(expected, Messages(optimize: true));

        string[] Messages(bool optimize) => [.. VelaCompiler.Compile(source, new VelaCompileOptions { Optimize = optimize }).Diagnostics.Select(static message => $"{message.Span} {message.Code} {message.Message}")];
    }

    [Fact]
    public void ObjectsKeepTheirChangesAndStructsAreCopies()
    {
        var output = GeneratedProgram.RunBothWays(Header + """
            fn main() -> Void {
                let groups = HashMap<Text, List<Int>>();
                for i in 0..10 {
                    let name = $"g{i % 3}";
                    if !groups.contains(name) { groups[name] = List<Int>(); }
                    groups[name].append(i);
                }
                print(groups["g0"].count);
                let points = HashMap<Int, Point>();
                points[1] = Point(5);
                if points.contains(1) { print(points[1].move()); print(points[1].move()); print(points[1].x); }
                if points.contains(1) { let pair = Pair(points[1].x, points[1].move()); print(pair.x + pair.y); print(points[1].x); }
                for i in 0..3 { if points.contains(1) { let copy = points[1]; print(copy.move() + points[1].x); } }
                let names = HashMap<Point, Int>();
                var place = Point(1);
                names[place] = 4;
                names[Point(2)] = 9;
                if names.contains(place) { place.x = 2; print(names[place]); }
                let maybe = HashMap<Int, Option<Int>>();
                maybe[1] = HashMap<Int, Int>().try_get(1);
                if maybe.contains(1) { print(maybe[1].value_or(7)); }
                let box = Box(1);
                box.map[4] = 8;
                print(box.find(4) + box.find(5));
            }
            """);
        Assert.StartsWith("4", output, StringComparison.Ordinal);
        Assert.EndsWith("9", output.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void OneSearchServesTheFieldsOfAClassAndTheGroupsOfAMap()
    {
        var code = GeneratedProgram.Generate(Program("let groups = HashMap<Int, List<Int>>(); if !groups.contains(k) { groups[k] = List<Int>(); } groups[k].append(1); s = groups[k].count;"), optimize: true);
        Assert.Contains("this.map.TryFind(by, out var ", code, StringComparison.Ordinal);
        Assert.Contains("groups.TryFind(k, out var ", code, StringComparison.Ordinal);
        Assert.DoesNotContain("groups.Get(", code, StringComparison.Ordinal);
        Assert.DoesNotContain("TryFind", GeneratedProgram.Generate(Program("if m.contains(k) { s = m[k]; }"), optimize: false), StringComparison.Ordinal);
    }

    // A read keeps the value when it is near the one before, and up to some distance from the search.
    [Theory]
    [InlineData(1, 10, 0, 0)]
    [InlineData(1, 200, 1, 1)]
    [InlineData(20, 40, 5, 12)]
    public void ALongFunctionDoesNotFollowEverythingAfterEachSearch(int reads, int statements, int least, int most)
    {
        var part = string.Concat(Enumerable.Repeat("s = (s * 31 + i) % 1000003; ", statements)) + "s += m[k]; ";
        var body = $"for i in 0..2 {{ if !m.contains(k) {{ return -1; }} s += m[k]; {string.Concat(Enumerable.Repeat(part, reads))} }}";
        var code = GeneratedProgram.Generate(Program(body), optimize: true);
        Assert.InRange(Count(code, "m.Get("), least, most);
        _ = GeneratedProgram.RunBothWays(Program(body));
    }

    // The compiler follows what comes after a search at most so many times in one function.
    [Theory]
    [InlineData("m", 10, 0)]
    [InlineData("m", 600, 1)]
    [InlineData("n", 600, 0)]
    public void AFunctionWithManySearchesTakesLittleToCompile(string map, int searches, int isSearchedAgain)
    {
        // The code never reads an element of `n`, so its searches cost nothing.
        var body = string.Concat(Enumerable.Repeat($"if !{map}.contains(k) {{ return -1; }} ", searches)) + "if !m.contains(k) { return -1; } s = m[k];";
        Assert.Equal(isSearchedAgain, Count(GeneratedProgram.Generate(Program(body), optimize: true), "m.Get("));
    }

    [Fact]
    public void AnEnumWithManyVariantsTakesLittleToCompile()
    {
        const int Size = 1_500;
        var source = new SourceText($$"""
            enum Wide { {{string.Join(", ", Enumerable.Range(0, Size).Select(static index => $"V{index}(value: Int)"))}} }
            fn same(value: Wide) -> Wide { return value; }
            fn work(m: HashMap<Int, Wide>, k: Int) -> Int {
                var s = 0;
                {{string.Concat(Enumerable.Repeat("if m.contains(k) { let one = same(m[k]); s += 1; } ", Size))}}
                return s;
            }
            fn main() -> Void { print(work(HashMap<Int, Wide>(), 1)); }
            """, "program.vela");
        AssertTheOptimizerUsesLittleMemory(source, times: 3);
    }

    // Looking at the calls after a search does not report a name that two modules have before its time.
    [Theory]
    [InlineData("if m.contains(k) { let name: Text = 1; let pair = Pair(1); print(m[k]); }")]
    [InlineData("if m.contains(k) { let pair = Pair(1); let name: Text = 1; print(m[k]); }")]
    [InlineData("while m.contains(k) { let name: Text = 1; let pair = Pair(1); print(m[k]); }")]
    public void MistakesKeepTheirOrder(string body)
    {
        VelaSourceDocument[] program =
        [
            Module("app.a", "public record Pair { x: Int; }"),
            Module("app.b", "public record Pair { x: Int; }"),
            Module("app.main", $"include app.a as a;\ninclude app.b as b;\nfn work(m: HashMap<Int, Int>, k: Int) -> Void {{ {body} }}\nfn main() -> Void {{ work(HashMap<Int, Int>(), 1); }}")
        ];
        var expected = Codes(optimize: false);
        Assert.Contains("VEL3002", expected);
        Assert.Contains("VEL3050", expected);
        Assert.Equal(expected, Codes(optimize: true));

        string[] Codes(bool optimize) => [.. VelaCompiler.Compile(program, options: new VelaCompileOptions { Optimize = optimize }).Diagnostics.Select(static message => message.Code)];

        static VelaSourceDocument Module(string name, string text) => new(new SourceText($"module {name};\n{text}", name + ".vela"));
    }

    // A name before a call means a module or a package, also when a map has that name. A build with a cache does not record types.
    [Theory]
    [InlineData("if words.contains(1) { words[1] += 1; } else { words[1] = 1; }")]
    [InlineData("if words.contains(1) { print(words[1]); }")]
    [InlineData("while words.contains(1) { print(words[1]); }")]
    [InlineData("words[1] = words.get_or(1, 0) + 1;")]
    [InlineData("words.set(1, words.get_or(1, 0) + 1);")]
    public void AModuleHidesTheMapWithItsName(string body)
    {
        foreach (var module in (string[])["vela.core.text", "app.words"])
        {
            VelaSourceDocument[] program =
            [
                new(new SourceText("fn words_size() -> Int { return 1; }", "lib.vela"), "app.words"),
                new(new SourceText($"include {module} as words;\nfn work(words: HashMap<Int, Int>) -> Void {{ {body} }}\nfn main() -> Void {{ work(HashMap<Int, Int>()); }}", "main.vela"))
            ];
            var expected = Messages(new VelaCompileOptions { Optimize = false });
            Assert.NotEmpty(expected);
            Assert.Equal(expected, Messages(new VelaCompileOptions { Optimize = true }));
            Assert.Equal(expected, Messages(new VelaCompileOptions { Optimize = true, SyntaxCache = new VelaSyntaxCache() }));

            string[] Messages(VelaCompileOptions options) => [.. VelaCompiler.Compile(program, options: options).Diagnostics.Select(static message => $"{message.Span} {message.Code} {message.Message}")];
        }
    }

    // A function of a package can change the map, also when a parameter has the name of the package.
    [Theory]
    [InlineData("contains", "List<Int>", "[2]")]
    [InlineData("contains", "HashMap<Int, Int>", "HashMap<Int, Int>()")]
    [InlineData("get_or", "HashMap<Int, Int>", "HashMap<Int, Int>()")]
    [InlineData("try_get", "HashMap<Int, Int>", "HashMap<Int, Int>()")]
    [InlineData("peek", "Stack<Int>", "Stack<Int>()")]
    [InlineData("append", "List<Int>", "[2]")]
    [InlineData("clear", "List<Int>", "[2]")]
    [InlineData("push", "Stack<Int>", "Stack<Int>()")]
    public void AFunctionOfAPackageCanChangeTheMap(string function, string type, string value)
    {
        VelaSourceDocument[] program =
        [
            new(new SourceText($"fn stack_{function}(m: HashMap<Int, Int>, k: Int) -> Int {{ m[k] = m[k] + 1; return 0; }}", "lib.vela"), "shop.stack"),
            new(new SourceText($$"""
                include shop.stack as stack;
                fn work(m: HashMap<Int, Int>, k: Int, stack: {{type}}) -> Int {
                    var s = 0;
                    if m.contains(k) { s = stack.{{function}}(m, k); s += m[k]; }
                    while m.contains(k) && s < 50 { s += stack.{{function}}(m, k) + m[k]; }
                    return s;
                }
                fn main() -> Void { let m = HashMap<Int, Int>(); m[1] = 10; print(work(m, 1, {{value}})); }
                """, "main.vela"))
        ];
        var compilation = VelaCompiler.Compile(program, options: new VelaCompileOptions { Optimize = true });
        Assert.False(compilation.HasErrors);
        Assert.DoesNotContain("TryFind", compilation.GeneratedSource, StringComparison.Ordinal);
    }

    // The compiler writes the code that a sum replaces to know its types, and the limits of the program do not count it.
    [Theory]
    [InlineData("A + B", 0, 45)]
    [InlineData("A + B", 196, 1)]
    [InlineData("key", 0, 90)]
    public void TheLimitsDoNotCountTheCodeThatASumReplaces(string key, int before, int sums)
    {
        var half = new string('a', 20_000);
        var name = "Key" + new string('y', 5_000);
        var map = key == "key" ? $"HashMap<{name}, Int>" : "HashMap<Text, Int>";
        var source = new SourceText($$"""
            const A = "{{half}}";
            const B = "{{half}}";
            record {{name}} { id: Long; }
            fn work(m: {{map}}, key: {{name}}) -> Void {
                {{string.Concat(Enumerable.Repeat("print(A + B); ", before))}}
                {{string.Concat(Enumerable.Repeat($"if m.contains({key}) {{ m.set({key}, m[{key}] + 1); }} else {{ m.set({key}, 1); }} ", sums))}}
            }
            fn main() -> Void { work({{map}}(), {{name}}(1L)); }
            """, "program.vela");
        Assert.Empty(VelaCompiler.Compile(source, new VelaCompileOptions { Optimize = false }).Diagnostics);
        Assert.Empty(VelaCompiler.Compile(source, new VelaCompileOptions { Optimize = true }).Diagnostics);
    }

    // Later stages, such as the check of the parallel loops, read the type of each expression, also of one that the optimizer does not write.
    [Theory]
    [InlineData("o.map.set(k, o.map.get_or(k, 0) + 1);")]
    [InlineData("o.map[k + 1] = o.map.get_or(k + 1, 0) + (k * 2);")]
    [InlineData("o.map[1] = o.map[1] + k;")]
    [InlineData("if o.map.contains(k) { o.map[k] += k; } else { o.map[k] = k; }")]
    [InlineData("if (!o.map.contains((k))) { o.map.set(k, 1); } else { o.map.set((k), o.map[k] + 1); }")]
    [InlineData("if o.map.contains(o.key + 1) { s = (o.map[o.key + 1]) * 2; }")]
    [InlineData("if !o.map.contains(xs[0]) { o.map[xs[0]] = 5; } s = o.map[xs[0]] + o.map[xs[0]];")]
    [InlineData("if !o.map.contains(-k) { o.map.set(-k, 5); } s = o.map[-k];")]
    [InlineData("for x in xs { if o.map.contains(x) && o.map[x] > 1 { s += o.map[x]; } }")]
    public void EachExpressionKeepsItsType(string body)
    {
        var (expected, types) = (Types(optimize: false), Types(optimize: true));
        Assert.Contains(expected, static type => type.EndsWith(" HashMap<Int, Int>", StringComparison.Ordinal));
        Assert.Equal(expected, types);

        string[] Types(bool optimize)
        {
            var program = VelaCompiler.Compile(new SourceText(Program(body), "program.vela"), new VelaCompileOptions { Optimize = optimize });
            Assert.False(program.HasErrors);
            return [.. OperationTree.Walk(program.ParseResult.Root).OfType<ExpressionSyntax>().Select(part => $"{part.Span} {part.GetType().Name} {program.Intermediate!.TypeOf(part)}")];
        }
    }

    private static void AssertTheOptimizerUsesLittleMemory(SourceText source, int times)
    {
        _ = Bytes(optimize: false);
        var (normal, optimized) = (Bytes(optimize: false), Bytes(optimize: true));
        Assert.True(optimized < normal * times, $"The optimizer used {optimized} bytes, and the rest of the compiler {normal}.");

        long Bytes(bool optimize)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.False(VelaCompiler.Compile(source, new VelaCompileOptions { Optimize = optimize }).HasErrors);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private static string Program(string body) => Header + $$"""
        fn work(m: HashMap<Int, Int>, a: HashMap<Int, Int>, n: HashMap<Int, Int>, xs: List<Int>, o: Box, start: Int) -> Int {
            var k = start;
            var s = 0;
            let move = if start > 2 { Move.To(1) } else { Move.Stay };
            {{body}}
            return s;
        }
        fn main() -> Void {
            for start in 0..6 {
                let m = HashMap<Int, Int>();
                let n = HashMap<Int, Int>();
                let o = Box(start);
                for i in 1..4 { m[i] = i * 10; n[i] = i * 100; o.map[i] = i * 1000; }
                let xs = [start, 2];
                try { print(work(m, m, n, xs, o, start)); } catch VelaRuntimeException error { print(error.message); }
                print(m.count * 100 + xs.count * 10 + o.hits + o.seen.count);
                for i in 0..8 { print(m.get_or(i, -1) + o.map.get_or(i, -1)); }
            }
        }
        """;

    private static int Count(string code, string text) => code.Split(" " + text).Length + code.Split("(" + text).Length - 2;
}
