use std::collections::HashMap;
use std::fmt::Write;
use std::hint::black_box;
use std::time::Instant;

fn nextk(k: i32) -> i32 {
    (k as i64 * 48271 % 2147483647) as i32
}

struct Parser<'a> {
    source: &'a [u8],
    position: usize,
    total: f64,
    items: i32,
}

impl Parser<'_> {
    fn value(&mut self) {
        match self.source[self.position] {
            b'{' => {
                self.position += 1;
                loop {
                    self.text();
                    self.position += 1;
                    self.value();
                    let d = self.source[self.position];
                    self.position += 1;
                    if d == b'}' {
                        return;
                    }
                }
            }
            b'[' => {
                self.position += 1;
                loop {
                    self.value();
                    let d = self.source[self.position];
                    self.position += 1;
                    if d == b']' {
                        return;
                    }
                }
            }
            b'"' => self.text(),
            b't' => {
                self.position += 4;
                self.items += 1;
            }
            _ => self.number(),
        }
    }

    fn text(&mut self) {
        self.position += 1;
        while self.source[self.position] != b'"' {
            self.position += 1;
            self.items += 1;
        }
        self.position += 1;
    }

    fn number(&mut self) {
        let mut number = 0.0;
        let mut c = self.source[self.position];
        while c.is_ascii_digit() {
            number = number * 10.0 + (c - b'0') as f64;
            self.position += 1;
            c = self.source[self.position];
        }
        if c == b'.' {
            self.position += 1;
            let mut scale = 0.1;
            c = self.source[self.position];
            while c.is_ascii_digit() {
                number += (c - b'0') as f64 * scale;
                scale *= 0.1;
                self.position += 1;
                c = self.source[self.position];
            }
        }
        self.total += number;
    }
}

fn t_json() -> i64 {
    let mut output = String::from("[");
    let mut k = 1;
    for i in 0..80000 {
        k = nextk(k);
        if i > 0 {
            output.push(',');
        }
        write!(output, "{{\"id\":{},\"name\":\"item {}\",\"price\":{}.25,\"tags\":[\"a\",\"bc\"],\"active\":true}}", i, k % 1000, k % 500).unwrap();
    }
    output.push(']');
    let mut parser = Parser {
        source: output.as_bytes(),
        position: 0,
        total: 0.0,
        items: 0,
    };
    parser.value();
    parser.total as i64 + parser.items as i64
}

fn heap_push(heap: &mut Vec<i64>, value: i64) {
    heap.push(value);
    let mut i = heap.len() - 1;
    while i > 0 {
        let parent = (i - 1) / 2;
        if heap[parent] <= value {
            break;
        }
        heap[i] = heap[parent];
        i = parent;
    }
    heap[i] = value;
}

fn heap_pop(heap: &mut Vec<i64>) -> i64 {
    let top = heap[0];
    let last = heap.pop().unwrap();
    let count = heap.len();
    if count == 0 {
        return top;
    }
    let mut i = 0;
    loop {
        let mut child = 2 * i + 1;
        if child >= count {
            break;
        }
        if child + 1 < count && heap[child + 1] < heap[child] {
            child += 1;
        }
        if heap[child] >= last {
            break;
        }
        heap[i] = heap[child];
        i = child;
    }
    heap[i] = last;
    top
}

fn t_dijkstra() -> i64 {
    let n = 500i32;
    let mut k = 1;
    let mut cost = vec![0i32; (n * n) as usize];
    for c in cost.iter_mut() {
        k = nextk(k);
        *c = k % 9 + 1;
    }
    let mut distance = vec![i32::MAX; (n * n) as usize];
    let mut heap: Vec<i64> = Vec::new();
    distance[0] = 0;
    heap_push(&mut heap, 0);
    while !heap.is_empty() {
        let entry = heap_pop(&mut heap);
        let node = (entry % 1048576) as i32;
        let d = (entry / 1048576) as i32;
        if d > distance[node as usize] {
            continue;
        }
        let (row, column) = (node / n, node % n);
        for side in 0..4 {
            let (mut r, mut c) = (row, column);
            match side {
                0 => r -= 1,
                1 => r += 1,
                2 => c -= 1,
                _ => c += 1,
            }
            if r >= 0 && r < n && c >= 0 && c < n {
                let next = (r * n + c) as usize;
                let reached = d + cost[next];
                if reached < distance[next] {
                    distance[next] = reached;
                    heap_push(&mut heap, reached as i64 * 1048576 + next as i64);
                }
            }
        }
    }
    distance.iter().map(|&d| d as i64).sum()
}

fn t_life() -> i64 {
    let n = 256usize;
    let mut k = 1;
    let mut cells = vec![0i32; n * n];
    let mut next = vec![0i32; n * n];
    for c in cells.iter_mut() {
        k = nextk(k);
        *c = if k % 3 == 0 { 1 } else { 0 };
    }
    for _ in 0..200 {
        for r in 0..n {
            let up = (r + n - 1) % n * n;
            let down = (r + 1) % n * n;
            let row = r * n;
            for c in 0..n {
                let left = if c == 0 { n - 1 } else { c - 1 };
                let right = if c == n - 1 { 0 } else { c + 1 };
                let near = cells[up + left]
                    + cells[up + c]
                    + cells[up + right]
                    + cells[row + left]
                    + cells[row + right]
                    + cells[down + left]
                    + cells[down + c]
                    + cells[down + right];
                next[row + c] = if near == 3 || near == 2 && cells[row + c] == 1 {
                    1
                } else {
                    0
                };
            }
        }
        std::mem::swap(&mut cells, &mut next);
    }
    (0..n * n)
        .map(|i| cells[i] as i64 * (i as i64 % 7 + 1))
        .sum()
}

fn t_lz() -> i64 {
    let n = 1000000usize;
    let mut data = vec![0i32; n];
    let mut k = 1;
    for i in 0..n {
        k = nextk(k);
        data[i] = if i < 64 || k % 16 == 0 {
            k % 26
        } else {
            data[i - 31 - (k % 2) as usize]
        };
    }
    let mut head = vec![-1i32; 65536];
    let mut tokens: Vec<i32> = Vec::new();
    let mut i = 0;
    while i < n {
        let mut length = 0;
        let mut back = 0;
        if i + 3 < n {
            let hash = ((data[i] * 1489 + data[i + 1] * 331 + data[i + 2] * 31) % 65536) as usize;
            let candidate = head[hash];
            head[hash] = i as i32;
            if candidate >= 0 {
                let candidate = candidate as usize;
                while length < 255 && i + length < n && data[candidate + length] == data[i + length]
                {
                    length += 1;
                }
                back = i - candidate;
            }
        }
        if length >= 4 {
            tokens.push(back as i32);
            tokens.push(length as i32);
            i += length;
        } else {
            tokens.push(0);
            tokens.push(data[i]);
            i += 1;
        }
    }
    let mut copy = vec![0i32; n];
    let mut at = 0;
    let mut t = 0;
    while t < tokens.len() {
        let back = tokens[t] as usize;
        let length = tokens[t + 1];
        t += 2;
        if back == 0 {
            copy[at] = length;
            at += 1;
        } else {
            for _ in 0..length {
                copy[at] = copy[at - back];
                at += 1;
            }
        }
    }
    let check = copy.iter().fold(0i64, |check, &value| {
        (check * 31 + value as i64) % 1000000007
    });
    check + tokens.len() as i64
}

fn t_vm() -> i64 {
    let code = black_box(vec![
        0, 0, 2, 0, 0, 0, 2, 1, 1, 1, 0, 1500000, 6, 0, 7, 36, 1, 0, 1, 1, 0, 3, 4, 0, 3, 0, 0,
        1000003, 5, 0, 2, 0, 8, 38, 9, 0, 9, 0, 1, 1, 0, 1, 3, 0, 2, 1, 8, 8,
    ]);
    let mut stack = vec![0i32; 16];
    let mut slots = vec![0i32; 4];
    let mut top = 0usize;
    let mut at = 0usize;
    loop {
        let operation = code[at];
        let argument = code[at + 1];
        at += 2;
        match operation {
            0 => {
                stack[top] = argument;
                top += 1;
            }
            1 => {
                stack[top] = slots[argument as usize];
                top += 1;
            }
            2 => {
                top -= 1;
                slots[argument as usize] = stack[top];
            }
            3 => {
                top -= 1;
                stack[top - 1] += stack[top];
            }
            4 => {
                top -= 1;
                stack[top - 1] *= stack[top];
            }
            5 => {
                top -= 1;
                stack[top - 1] %= stack[top];
            }
            6 => {
                top -= 1;
                stack[top - 1] = if stack[top - 1] < stack[top] { 1 } else { 0 };
            }
            7 => {
                top -= 1;
                if stack[top] == 0 {
                    at = argument as usize;
                }
            }
            8 => at = argument as usize,
            _ => return slots[0] as i64,
        }
    }
}

fn t_bigint() -> i64 {
    let mut limbs = vec![1i64];
    for factor in 2..=5000i64 {
        let mut carry = 0;
        for limb in limbs.iter_mut() {
            let value = *limb * factor + carry;
            *limb = value % 1000000000;
            carry = value / 1000000000;
        }
        while carry > 0 {
            limbs.push(carry % 1000000000);
            carry /= 1000000000;
        }
    }
    let mut digits = 0;
    for &limb in &limbs {
        let mut rest = limb;
        while rest > 0 {
            digits += rest % 10;
            rest /= 10;
        }
    }
    digits
}

fn t_hash32() -> i64 {
    let mut seed = 1;
    let mut constants = vec![0u32; 64];
    for c in constants.iter_mut() {
        seed = nextk(seed);
        *c = seed as u32;
    }
    let mut state = vec![0u32; 8];
    for s in state.iter_mut() {
        seed = nextk(seed);
        *s = seed as u32;
    }
    let mut w = vec![0u32; 64];
    for block in 0..60000u32 {
        for i in 0..16 {
            w[i] = block.wrapping_mul(2654435).wrapping_add(i as u32 * 40503);
        }
        for i in 16..64 {
            let s0 = w[i - 15].rotate_right(7) ^ w[i - 15].rotate_right(18) ^ (w[i - 15] >> 3);
            let s1 = w[i - 2].rotate_right(17) ^ w[i - 2].rotate_right(19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16]
                .wrapping_add(s0)
                .wrapping_add(w[i - 7])
                .wrapping_add(s1);
        }
        let (mut a, mut b, mut c, mut d) = (state[0], state[1], state[2], state[3]);
        let (mut e, mut f, mut g, mut h) = (state[4], state[5], state[6], state[7]);
        for i in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let choice = (e & f) ^ (!e & g);
            let t1 = h
                .wrapping_add(s1)
                .wrapping_add(choice)
                .wrapping_add(constants[i])
                .wrapping_add(w[i]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let majority = (a & b) ^ (a & c) ^ (b & c);
            h = g;
            g = f;
            f = e;
            e = d.wrapping_add(t1);
            d = c;
            c = b;
            b = a;
            a = t1.wrapping_add(s0).wrapping_add(majority);
        }
        for (s, x) in state.iter_mut().zip([a, b, c, d, e, f, g, h]) {
            *s = s.wrapping_add(x);
        }
    }
    state.iter().fold(0, |result, s| result ^ s) as i64
}

struct Edge {
    from: i32,
    to: i32,
    weight: i32,
}

fn root_of(parents: &mut [i32], start: i32) -> i32 {
    let mut x = start;
    while parents[x as usize] != x {
        parents[x as usize] = parents[parents[x as usize] as usize];
        x = parents[x as usize];
    }
    x
}

fn t_kruskal() -> i64 {
    let n = 100000;
    let mut k = 1;
    let mut edges = Vec::new();
    for _ in 0..400000 {
        k = nextk(k);
        let from = k % n;
        k = nextk(k);
        let to = k % n;
        k = nextk(k);
        edges.push(Edge {
            from,
            to,
            weight: k % 1000000,
        });
    }
    edges.sort_unstable_by_key(|edge| edge.weight);
    let mut parents: Vec<i32> = (0..n).collect();
    let mut total = 0i64;
    for edge in &edges {
        let a = root_of(&mut parents, edge.from);
        let b = root_of(&mut parents, edge.to);
        if a != b {
            parents[a as usize] = b;
            total += edge.weight as i64;
        }
    }
    total
}

struct Tree {
    key: i32,
    left: Option<Box<Tree>>,
    right: Option<Box<Tree>>,
}

fn t_bst() -> i64 {
    let mut k = nextk(1);
    let mut root = Box::new(Tree {
        key: k,
        left: None,
        right: None,
    });
    let mut depth = 0i64;
    for _ in 0..200000 {
        k = nextk(k);
        let mut node = &mut root;
        while k != node.key {
            depth += 1;
            let side = if k < node.key {
                &mut node.left
            } else {
                &mut node.right
            };
            if side.is_none() {
                *side = Some(Box::new(Tree {
                    key: k,
                    left: None,
                    right: None,
                }));
                break;
            }
            node = side.as_mut().unwrap();
        }
    }
    depth
}

fn t_knapsack() -> i64 {
    let capacity = 100000usize;
    let mut best = vec![0i32; capacity + 1];
    let mut k = 1;
    for _ in 0..200 {
        k = nextk(k);
        let weight = (k % 5000 + 1) as usize;
        k = nextk(k);
        let value = k % 1000 + 1;
        for c in (weight..=capacity).rev() {
            let taken = best[c - weight] + value;
            if taken > best[c] {
                best[c] = taken;
            }
        }
    }
    best[capacity] as i64
}

fn t_lu() -> i64 {
    let n = 450usize;
    let mut k = 1;
    let mut a = vec![0f64; n * n];
    for x in a.iter_mut() {
        k = nextk(k);
        *x = (k % 1000) as f64 / 10.0 + 1.0;
    }
    let mut sum = 0.0;
    for c in 0..n {
        let mut pivot = c;
        for r in c + 1..n {
            if a[r * n + c].abs() > a[pivot * n + c].abs() {
                pivot = r;
            }
        }
        if pivot != c {
            for j in 0..n {
                a.swap(c * n + j, pivot * n + j);
            }
        }
        let diagonal = a[c * n + c];
        sum += diagonal.abs();
        for r in c + 1..n {
            let factor = a[r * n + c] / diagonal;
            for j in c..n {
                a[r * n + j] -= factor * a[c * n + j];
            }
        }
    }
    (sum * 10.0) as i64
}

struct Usage<'a> {
    name: &'a str,
    order: usize,
    requests: i32,
    bytes: i64,
}

fn t_logs() -> i64 {
    let mut output = String::new();
    let mut k = 1;
    for i in 0..100000 {
        k = nextk(k);
        writeln!(
            output,
            "2026-01-02 user{} GET /page/{} 200 {}",
            k % 2000,
            i % 50,
            k % 10000
        )
        .unwrap();
    }
    let mut usages: HashMap<&str, Usage> = HashMap::new();
    for line in output.lines() {
        let fields: Vec<&str> = line.split(' ').collect();
        let order = usages.len();
        let usage = usages.entry(fields[1]).or_insert_with(|| Usage {
            name: fields[1],
            order,
            requests: 0,
            bytes: 0,
        });
        usage.requests += 1;
        usage.bytes += fields[5].parse::<i32>().unwrap_or(0) as i64;
    }
    let mut sorted: Vec<Usage> = usages.into_values().collect();
    sorted.sort_unstable_by(|a, b| b.bytes.cmp(&a.bytes).then(a.order.cmp(&b.order)));
    sorted.iter().fold(0i64, |result, usage| {
        (result * 31 + usage.bytes + usage.requests as i64 + usage.name.len() as i64) % 1000000007
    })
}

fn t_collatz() -> i64 {
    let mut longest = 0;
    let mut best = 0;
    for start in 1..300000i64 {
        let mut n = start;
        let mut steps = 0;
        while n != 1 {
            n = if n % 2 == 0 { n / 2 } else { 3 * n + 1 };
            steps += 1;
        }
        if steps > longest {
            longest = steps;
            best = start;
        }
    }
    best * 1000 + longest
}

enum Token {
    Number(f64),
    Add,
    Subtract,
    Average,
}

fn t_rpn() -> i64 {
    let mut tokens = vec![Token::Number(1.0)];
    let mut k = 1;
    for _ in 0..200000 {
        k = nextk(k);
        tokens.push(Token::Number((k % 100) as f64));
        tokens.push(match k % 4 {
            0 => Token::Add,
            1 => Token::Subtract,
            _ => Token::Average,
        });
    }
    let mut stack = vec![0f64; 8];
    let mut total = 0.0;
    for _ in 0..20 {
        let mut top = 0;
        for token in &tokens {
            match token {
                Token::Number(value) => {
                    stack[top] = *value;
                    top += 1;
                }
                Token::Add => {
                    top -= 1;
                    stack[top - 1] += stack[top];
                }
                Token::Subtract => {
                    top -= 1;
                    stack[top - 1] -= stack[top];
                }
                Token::Average => {
                    top -= 1;
                    stack[top - 1] = (stack[top - 1] + stack[top]) * 0.5;
                }
            }
        }
        total += stack[0];
    }
    (total * 10.0) as i64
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

fn main() {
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
