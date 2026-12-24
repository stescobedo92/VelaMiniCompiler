use std::collections::HashMap;
use std::fmt::Write;
use std::hint::black_box;
use std::time::Instant;

fn nextk(k: i32) -> i32 {
    (k as i64 * 48271 % 2147483647) as i32
}
fn fib(n: i32) -> i32 {
    if n < 2 { n } else { fib(n - 1) + fib(n - 2) }
}
fn t_fib() -> i64 {
    fib(black_box(40)) as i64
}
fn t_sieve() -> i64 {
    let n = 20000000usize;
    let mut a = vec![false; n + 1];
    let mut c = 0;
    for i in 2..=n {
        if !a[i] {
            c += 1;
            let mut j = i * i;
            while j <= n {
                a[j] = true;
                j += i;
            }
        }
    }
    c
}
fn t_matrix() -> i64 {
    let n = 512usize;
    let mut a = vec![0f64; n * n];
    let mut b = vec![0f64; n * n];
    let mut c = vec![0f64; n * n];
    for i in 0..n * n {
        a[i] = (i % 7) as f64;
        b[i] = (i % 5) as f64;
    }
    for i in 0..n {
        for k in 0..n {
            let x = a[i * n + k];
            for j in 0..n {
                c[i * n + j] += x * b[k * n + j];
            }
        }
    }
    c.iter().sum::<f64>() as i64
}
#[derive(Clone, Copy)]
struct Body {
    x: f64,
    y: f64,
    z: f64,
    vx: f64,
    vy: f64,
    vz: f64,
    m: f64,
}
fn t_nbody() -> i64 {
    let mut b: Vec<Body> = (0..5)
        .map(|i| {
            let f = i as f64;
            Body {
                x: f * 1.5 + 1.0,
                y: f * 0.7,
                z: f * 0.3,
                vx: 0.01 * f,
                vy: 0.02 * f,
                vz: 0.03,
                m: 1.0 + f,
            }
        })
        .collect();
    for _ in 0..2000000 {
        for i in 0..5 {
            for j in i + 1..5 {
                let (l, r) = b.split_at_mut(j);
                let p = &mut l[i];
                let q = &mut r[0];
                let dx = p.x - q.x;
                let dy = p.y - q.y;
                let dz = p.z - q.z;
                let d = dx * dx + dy * dy + dz * dz;
                let g = 0.001 / (d * d.sqrt());
                p.vx -= dx * q.m * g;
                p.vy -= dy * q.m * g;
                p.vz -= dz * q.m * g;
                q.vx += dx * p.m * g;
                q.vy += dy * p.m * g;
                q.vz += dz * p.m * g;
            }
        }
        for p in b.iter_mut() {
            p.x += 0.001 * p.vx;
            p.y += 0.001 * p.vy;
            p.z += 0.001 * p.vz;
        }
    }
    (b[0].x * 1e6) as i64
}
fn t_map() -> i64 {
    let mut m: HashMap<i32, i32> = HashMap::new();
    let mut k = 1i32;
    for i in 0..2000000 {
        k = ((k as i64 * 48271) % 2147483647) as i32;
        m.insert(k, i);
    }
    let mut s = 0i64;
    k = 1;
    for _ in 0..2000000 {
        k = ((k as i64 * 48271) % 2147483647) as i32;
        s += m[&k] as i64;
    }
    s
}
struct Node {
    l: Option<Box<Node>>,
    r: Option<Box<Node>>,
}
fn make(d: i32) -> Box<Node> {
    if d == 0 {
        Box::new(Node { l: None, r: None })
    } else {
        Box::new(Node {
            l: Some(make(d - 1)),
            r: Some(make(d - 1)),
        })
    }
}
fn count(n: &Node) -> i32 {
    match (&n.l, &n.r) {
        (Some(l), Some(r)) => 1 + count(l) + count(r),
        _ => 1,
    }
}
fn t_trees() -> i64 {
    let mut s = 0;
    for _ in 0..20 {
        s += count(&make(17)) as i64;
    }
    s
}
fn t_fannkuch() -> i64 {
    let n = black_box(10usize);
    let mut p1: Vec<i32> = (0..n as i32).collect();
    let mut p = vec![0i32; n];
    let mut c = vec![0i32; n];
    let (mut checksum, mut best, mut index, mut r) = (0i32, 0i32, 0i32, n);
    loop {
        while r != 1 {
            c[r - 1] = r as i32;
            r -= 1;
        }
        for i in 0..n {
            p[i] = p1[i];
        }
        let mut flips = 0;
        let mut k = p[0];
        while k != 0 {
            let mut lo = 0usize;
            let mut hi = k as usize;
            while lo < hi {
                let t = p[lo];
                p[lo] = p[hi];
                p[hi] = t;
                lo += 1;
                hi -= 1;
            }
            flips += 1;
            k = p[0];
        }
        if flips > best {
            best = flips;
        }
        if index % 2 == 0 {
            checksum += flips;
        } else {
            checksum -= flips;
        }
        loop {
            if r == n {
                return checksum as i64 * 1000 + best as i64;
            }
            let first = p1[0];
            for i in 0..r {
                p1[i] = p1[i + 1];
            }
            p1[r] = first;
            c[r] -= 1;
            if c[r] > 0 {
                break;
            }
            r += 1;
        }
        index += 1;
    }
}
fn cell(i: i32, j: i32) -> f64 {
    1.0 / (((i + j) * (i + j + 1) / 2 + i + 1) as f64)
}
fn mul(n: usize, v: &[f64], o: &mut [f64]) {
    for i in 0..n {
        let mut s = 0.0;
        for j in 0..n {
            s += cell(i as i32, j as i32) * v[j];
        }
        o[i] = s;
    }
}
fn mult(n: usize, v: &[f64], o: &mut [f64]) {
    for i in 0..n {
        let mut s = 0.0;
        for j in 0..n {
            s += cell(j as i32, i as i32) * v[j];
        }
        o[i] = s;
    }
}
fn t_spectral() -> i64 {
    let n = black_box(1000usize);
    let mut u = vec![1.0; n];
    let mut v = vec![0.0; n];
    let mut t = vec![0.0; n];
    for _ in 0..10 {
        mul(n, &u, &mut t);
        mult(n, &t, &mut v);
        mul(n, &v, &mut t);
        mult(n, &t, &mut u);
    }
    let (mut a, mut b) = (0.0, 0.0);
    for i in 0..n {
        a += u[i] * v[i];
        b += v[i] * v[i];
    }
    ((a / b as f64).sqrt() * 1e9) as i64
}
fn t_mandelbrot() -> i64 {
    let n = black_box(1000);
    let mut inside = 0;
    for y in 0..n {
        let ci = 2.0 * y as f64 / n as f64 - 1.0;
        for x in 0..n {
            let cr = 2.0 * x as f64 / n as f64 - 1.5;
            let (mut zr, mut zi) = (0.0f64, 0.0f64);
            let mut i = 0;
            while i < 50 && zr * zr + zi * zi <= 4.0 {
                let t = zr * zr - zi * zi + cr;
                zi = 2.0 * zr * zi + ci;
                zr = t;
                i += 1;
            }
            if i == 50 {
                inside += 1;
            }
        }
    }
    inside
}
fn place(row: usize, n: usize, c: &mut [bool], l: &mut [bool], r: &mut [bool]) -> i32 {
    if row == n {
        return 1;
    }
    let mut total = 0;
    for k in 0..n {
        if !c[k] && !l[row + k] && !r[row + n - k] {
            c[k] = true;
            l[row + k] = true;
            r[row + n - k] = true;
            total += place(row + 1, n, c, l, r);
            c[k] = false;
            l[row + k] = false;
            r[row + n - k] = false;
        }
    }
    total
}
fn t_queens() -> i64 {
    let n = black_box(12usize);
    place(
        0,
        n,
        &mut vec![false; n],
        &mut vec![false; 2 * n],
        &mut vec![false; 2 * n + 1],
    ) as i64
}
fn qs(a: &mut [i32], first: i32, last: i32) {
    let (mut lo, mut hi) = (first, last);
    let p = a[((first + last) / 2) as usize];
    while lo <= hi {
        while a[lo as usize] < p {
            lo += 1;
        }
        while a[hi as usize] > p {
            hi -= 1;
        }
        if lo <= hi {
            let t = a[lo as usize];
            a[lo as usize] = a[hi as usize];
            a[hi as usize] = t;
            lo += 1;
            hi -= 1;
        }
    }
    if first < hi {
        qs(a, first, hi);
    }
    if lo < last {
        qs(a, lo, last);
    }
}
fn t_quicksort() -> i64 {
    let n = 1000000;
    let mut a = vec![0i32; n];
    let mut k = 1;
    for i in 0..n {
        k = nextk(k);
        a[i] = k;
    }
    qs(&mut a, 0, n as i32 - 1);
    let mut s = 0i64;
    for i in (0..n).step_by(1000) {
        s += a[i] as i64;
    }
    s
}
fn t_levenshtein() -> i64 {
    let n = black_box(5000usize);
    let mut a = vec![0i32; n];
    let mut b = vec![0i32; n];
    let mut k = 1;
    for i in 0..n {
        k = nextk(k);
        a[i] = k % 26;
        k = nextk(k);
        b[i] = k % 26;
    }
    let mut p: Vec<i32> = (0..=n as i32).collect();
    let mut c = vec![0i32; n + 1];
    for i in 1..=n {
        c[0] = i as i32;
        for j in 1..=n {
            let mut x = p[j - 1];
            if a[i - 1] != b[j - 1] {
                x += 1;
            }
            if p[j] + 1 < x {
                x = p[j] + 1;
            }
            if c[j - 1] + 1 < x {
                x = c[j - 1] + 1;
            }
            c[j] = x;
        }
        std::mem::swap(&mut p, &mut c);
    }
    p[n] as i64
}
fn t_crc() -> i64 {
    let mut t = vec![0u32; 256];
    for i in 0..256 {
        let mut c = i as u32;
        for _ in 0..8 {
            c = if c & 1 != 0 {
                (c >> 1) ^ 3988292384
            } else {
                c >> 1
            };
        }
        t[i] = c;
    }
    let d: Vec<u32> = (0..1000000i32).map(|i| (i * 7 % 256) as u32).collect();
    let mut crc = 4294967295u32;
    for _ in 0..40 {
        for i in 0..d.len() {
            crc = (crc >> 8) ^ t[((crc ^ d[i]) & 255) as usize];
        }
    }
    crc as i64
}
trait Shape {
    fn area(&self, s: f64) -> f64;
}
struct Square {
    side: f64,
}
struct Circle {
    r: f64,
}
struct Triangle {
    b: f64,
    h: f64,
}
impl Shape for Square {
    fn area(&self, s: f64) -> f64 {
        self.side * self.side * s
    }
}
impl Shape for Circle {
    fn area(&self, s: f64) -> f64 {
        3.0 * self.r * self.r * s
    }
}
impl Shape for Triangle {
    fn area(&self, s: f64) -> f64 {
        self.b * self.h * 0.5 * s
    }
}
fn t_shapes() -> i64 {
    let mut v: Vec<Box<dyn Shape>> = vec![];
    let mut k = 1;
    for _ in 0..1000 {
        k = nextk(k);
        let d = (k % 10) as f64;
        v.push(if k % 3 == 0 {
            Box::new(Square { side: d })
        } else if k % 3 == 1 {
            Box::new(Circle { r: d })
        } else {
            Box::new(Triangle { b: d, h: 2.0 })
        });
    }
    let mut total = 0.0;
    for r in 0..20000 {
        let s = (r % 4) as f64;
        for x in &v {
            total += x.area(s);
        }
    }
    total as i64
}
fn t_graph() -> i64 {
    let n = 200000usize;
    let mut e: Vec<Vec<i32>> = vec![vec![]; n];
    let mut k = 1;
    for i in 0..n * 5 {
        k = nextk(k);
        e[i % n].push(k % n as i32);
    }
    let mut total = 0i64;
    for r in 0..4usize {
        let mut d = vec![-1i32; n];
        let mut q = vec![r as i32];
        d[r] = 0;
        let mut h = 0;
        while h < q.len() {
            let x = q[h] as usize;
            h += 1;
            for &y in &e[x] {
                if d[y as usize] < 0 {
                    d[y as usize] = d[x] + 1;
                    q.push(y);
                }
            }
        }
        for x in d {
            total += x as i64;
        }
    }
    total
}
fn t_words() -> i64 {
    let mut m: HashMap<String, i32> = HashMap::new();
    let mut k = 1;
    for _ in 0..1000000 {
        k = nextk(k);
        *m.entry(format!("word{}", k % 5000)).or_insert(0) += 1;
    }
    let mut most = 0;
    for i in 0..5000 {
        let c = m[&format!("word{}", i)];
        if c > most {
            most = c;
        }
    }
    most as i64
}
fn apply<F: Fn(i64) -> i64>(v: &[i64], f: F) -> i64 {
    let mut t = 0;
    for &x in v {
        t += f(x);
    }
    t
}
fn t_closures() -> i64 {
    let v: Vec<i64> = (0..10000).collect();
    let mut t = 0;
    for r in 0..3000i64 {
        t += apply(black_box(&v), |x| x % 7 + r);
    }
    t
}
fn run(n: &str, f: fn() -> i64) {
    if std::env::args().nth(1).is_some_and(|chosen| chosen != n) {
        return;
    }
    let mut best = 1e9f64;
    let mut r = 0;
    for _ in 0..5 {
        let a = Instant::now();
        r = black_box(f());
        best = best.min(a.elapsed().as_secs_f64() * 1000.0);
    }
    println!("{} {:.1} {}", n, best, r);
}

struct Sale {
    id: i32,
    total: i32,
}
fn t_sort() -> i64 {
    let mut sales = Vec::new();
    let mut k = 1;
    for i in 0..500000 {
        k = nextk(k);
        sales.push(Sale { id: i, total: k % 100000 });
    }
    sales.sort_by(|a, b| a.total.cmp(&b.total).then(a.id.cmp(&b.id)));
    sales.iter().fold(0i64, |result, sale| (result * 31 + sale.id as i64) % 1000000007)
}
fn t_text() -> i64 {
    let mut output = String::new();
    let mut k = 1;
    for i in 0..200000 {
        k = nextk(k);
        writeln!(output, "{};item {};{}", i, k % 1000, k).unwrap();
    }
    let mut total = 0i64;
    for line in output.lines() {
        let fields: Vec<&str> = line.split(';').collect();
        total += fields[0].parse::<i32>().unwrap() as i64 + fields[1].len() as i64 + fields[2].parse::<i32>().unwrap() as i64;
    }
    total
}
fn main() {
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
