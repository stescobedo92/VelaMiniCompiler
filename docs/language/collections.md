---
title: Collections
description: Ordering, ownership, iteration, and complexity guarantees for every Vela collection.
---

# Collections

Vela collections are concrete runtime types. Their iteration order and failure behavior are part of the API, so programs do not depend on hash-table accidentals.

## Choosing a collection

| Need | Type | Iteration order | Main operations |
| --- | --- | --- | --- |
| Growable sequence | `List<T>` / `Vector<T>` | Index order | Append amortized O(1), index O(1) |
| Fixed-size slots | `Array<T>` | Index order | Index O(1) |
| Unique values | `HashSet<T>` | Unspecified | Add/contains/remove expected O(1) |
| Key/value lookup | `HashMap<K, V>` | Unspecified | Get/set/remove expected O(1) |
| Key order = sorted order | `SortedMap<K, V>`, `SortedSet<T>` | Ascending key/value | Ordered operations O(log n) |
| Key order = insertion order | `OrderedMap<K, V>` | First-insertion order | Get/set/remove expected O(1) |
| Several values per key | `MultiMap<K, V>` | First-seen keys, then value insertion | Add expected O(1), grouped lookup |
| Bounded recency cache | `LruCache<K, V>` | Most recent to least recent | Get/set/evict expected O(1) |
| Prefix search | `Trie<V>` | Ordinal key order | O(key length) lookup/insert |
| FIFO / LIFO | `Queue<T>`, `Stack<T>` | Service order | Ends O(1) amortized |
| Fixed overwrite buffer | `RingBuffer<T>` | Oldest to newest | Ends O(1) |
| Both ends | `Deque<T>`, `LinkedList<T>` | Front to back | Ends O(1) |
| Smallest first | `PriorityQueue<T>` | Heap order while iterating | Push/pop O(log n) |
| Connected components | `UnionFind<T>` | Element insertion order | Almost O(1) amortized `find`/`union` |
| Producer/consumer handoff | `Channel<T>` | Delivery order | Bounded or unbounded sends |
| Dense integer membership | `BitSet` | Ascending set indexes | O(1) word operations |

The key of a map and the element of a set need equality: a number, `Text`, `Bool`, `Date`, `Instant`, `Uuid`, a record, an enum, a struct, an optional value, a `Result`, or a tuple of them. In generic code, declare the type parameter as `K: Equatable`. Without it the compiler reports `VEL3006`.

```vela
class Cache<K: Equatable, V>(load: Fn<(K), V>) {
    private values: HashMap<K, V> = HashMap<K, V>();

    fn get(key: K) -> V {
        if !self.values.contains(key) {
            self.values.set(key, load(key));
        }
        return self.values[key];
    }
}
```

## Types with an order {#order}

`sort`, `binary_search`, the key of `sort_by`, `SortedMap`, `SortedSet` and `PriorityQueue` need a type with an order: a number, `Text`, `Bool`, `Date`, `Instant`, or an enum without data. Text is compared by its UTF-16 codes, so `"Z"` comes before `"a"` on every computer. An enum follows the order of its declaration. In generic code, declare the type parameter as `T: Comparable`. Without an order the compiler reports `VEL3006`.

## List

`list.copy()` returns a list with the same elements. `list.insert(index, value)` moves the elements from that position one place to the right, and an index equal to `count` adds the value at the end. `list.remove_at(index)` returns the element that it removes. Both cost O(n) because they move the elements that follow, and an invalid index fails with the location of the call.

```vela
let steps = ["pack", "send"];
let changed = steps.copy();
changed.insert(0, "pay");
print(changed.remove_at(1)); // pack
print(steps.count);          // 2
```

::: info Since Vela 0.8.0
These three operations need Vela 0.8.0 or later.
:::

### Sort, search and transform {#list-operations}

```vela
fn amount_of(order: Order) -> Int {
    return order.amount;
}

fn main() -> Void {
    let orders = [Order("Eva", 30), Order("Ana", 10), Order("Leo", 30)];

    orders.sort_by(amount_of);                      // Ana, Eva, Leo
    orders.sort_with(fn(left: Order, right: Order) -> Int {
        return right.amount - left.amount;          // Eva, Leo, Ana
    });

    print(orders.map(amount_of).sum());             // 70
    print(orders.any(fn(order: Order) -> Bool { return order.amount > 20; })); // True

    let numbers = [5, 3, 8];
    numbers.sort();
    print(numbers.first().value);                   // 3
    print(numbers.index_of(8).value_or(-1));        // 2
    print(numbers.slice(1, 2).sum());               // 13
}
```

| Method | Result | Notes |
| --- | --- | --- |
| `sort()` | | Smallest first. The type needs an [order](#order) |
| `sort_by(key)` | | Calls `key` once for each element. Equal keys keep their order |
| `sort_with(compare)` | | `compare` returns a negative number, 0 or a positive number. Equal elements keep their order |
| `reverse()` | | |
| `append_all(other)` | | Adds the elements of a `List` or an `Array` |
| `contains(value)` | `Bool` | Compares like `==` |
| `index_of(value)` | `Int?` | The first equal element |
| `binary_search(value)` | `Int?` | The first equal element of a list that is already sorted, in O(log n) |
| `first()`, `last()` | `T?` | Without value when the list is empty |
| `is_empty` | `Bool` | A value like `count`, without parentheses. Every collection with `count` has it |
| `slice(start, count)` | `List<T>` | A copy of a part |
| `map(function)` | `List<R>` | The results of the function |
| `filter(function)` | `List<T>` | The elements for which the function returns `true` |
| `any(function)`, `all(function)` | `Bool` | Stop at the first element that decides the result. For an empty list, `any` is `false` and `all` is `true` |
| `sum()` | `T` | Only for numbers. The sum of an empty list is 0 |

A part outside the list, a sum that does not fit in its type and a failure of your function reach `catch VelaRuntimeException`. `sort_by` and `sort_with` leave the list as it was when the function fails.

A function that receives the elements cannot change the list. The method then fails with `VelaConcurrencyException`. A `for` loop has the same rule: `sort`, `reverse` and `append_all` change the list, so do not call them on the list that the loop walks.

::: info Since Vela 0.9.0
The methods of this section and the next two need Vela 0.9.0 or later.
:::

## Array

`array.sort()`, `array.fill(value)`, `array.reverse()`, `array.contains(value)` and `array.index_of(value)` work like the ones of a list. `array.copy()` returns an array of the same length. `sort` fails when an element of `Text`, or of another type without a default value, was never assigned.

```vela
let slots = Array<Int>(4);
slots.fill(7);
slots[2] = 1;
slots.sort();
print(slots[0]); // 1
```

## Shared storage and snapshots {#storage}

`Slice<T>` gives a window into an `Array<T>`. Its indexes start at zero. Both the slice and the array see writes to the same cells. The `slice` method on a list still makes a copy.

```vela
let prices = Array<Int>(4);
let items = ColumnarTable<Int>(4);
items.put("price", prices);
let last = Slice<Int>(items.column("price"), 2, 2);
last.set(0, 12);
print(prices[2]); // 12
```

| Constructor | Contents and operations |
| --- | --- |
| `ColumnarTable<T>(rows)` | Each `put(name, array)` attaches or replaces a column of exactly `rows` elements. `column(name)` returns the shared array. Names are case sensitive. |
| `SmallList<T>()` | `append` stores the first four elements inline and moves them into a growing buffer on the fifth append. Read by index or with `get(i)`. |
| `FrozenMap<K, V>(map)` | A shallow snapshot of a `HashMap`. Read with `contains(key)`, `get_or(key, fallback)` or `[key]`. Its hash is not seeded, so do not use it for keys that an untrusted client chooses. Replacing a value in the source leaves the snapshot intact. |
| `FrozenSet<T>(set)` | A membership snapshot of a `HashSet`. Use `contains(value)`. Like `FrozenMap`, it is for trusted values only. |
| `CsrGraph(rows)` | Copies a list of adjacency lists. `degree(v)` counts outgoing edges and `neighbor(v, i)` reads the destination in insertion order. Each destination must be an existing vertex. |
| `Matrix<T>(rows, columns)` | Dense row-major cells. Use `get(r, c)` and `set(r, c, value)`. For `Double`, `a.multiply(b)` requires as many columns in `a` as rows in `b` and returns a new matrix. |
| `Tensor<T>(shape)` | Copies the list of dimensions. Supply one index per dimension to `get(indices)` or `set(indices, value)`. |

For a graph, `count` is the number of vertices. For a table it is the number of rows, and for a matrix or tensor it is the total number of cells. Indexes start at zero. The [performance guide](../guides/performance-tuning) explains how to compare storage choices.

## Maps and sets {#maps-and-sets}

`HashMap`, `SortedMap` and `OrderedMap` have `keys()`, `values()` and `get_or(key, fallback)`. The two lists are copies in the iteration order of the map. `HashSet` has `union`, `intersect` and `except`, which return a new set.

```vela
let ages = HashMap<Text, Int>();
ages.set("Eva", 41);
ages.set("Ana", 30);

let names = ages.keys();
names.sort();
print(names.first().value);    // Ana
print(ages.get_or("Leo", 0));  // 0

let morning = HashSet<Text>();
morning.add("Eva");
let evening = HashSet<Text>();
evening.add("Eva");
evening.add("Ana");
print(morning.union(evening).count);         // 2
print(evening.except(morning).contains("Ana")); // True
```

## Values that can be missing {#value-or}

An optional value has `value_or(fallback)`. A `Result` has `value_or(fallback)` and `is_ok`. The program computes the fallback always, also when it is not needed. When it is expensive, test `has_value` or `is_ok` first.

```vela
let port = text.try_parse_int(env.get_or("PORT", "")).value_or(8080);
```

## OrderedMap

Updating an existing key does not move it. Removing and re-adding a key makes it the newest key.

```vela
var steps = OrderedMap<Text, Int>();
steps["build"] = 20;
steps.set("test", 10);
steps["build"] = 25;

for (name, seconds) in steps {
    print(name);    // build, then test
    print(seconds); // 25, then 10
}
print(steps.first_key().value);
```

Use `OrderedMap` for JSON-like objects, menus, configuration layers, and reports where display order matters but alphabetical order would be wrong.

## MultiMap

`MultiMap.count` counts distinct keys. `value_count()` counts flattened entries. `get_all` and `keys()` return snapshots, so mutating the returned `List` cannot corrupt the map.

```vela
var members = MultiMap<Text, Text>();
members.add("admins", "Ada");
members.add("admins", "Mira");
members.add("guests", "Grace");

print(members.count);                  // 2 keys
print(members.value_count());          // 3 values
print(members.get_all("admins").count); // 2
print(members.contains("admins", "Mira"));
```

Iteration flattens entries as `(key, value)` pairs in first-seen key order and insertion order within each key.

## LruCache

The constructor capacity is the maximum number of entries and must be positive. `set`, indexing, and `try_get` mark an entry as recently used; `contains` intentionally does not.

```vela
var cache = LruCache<Text, Int>(2);
cache.set("a", 1);
cache.set("b", 2);
print(cache.try_get("a").value); // "a" is now newest
cache.set("c", 3);               // evicts "b"
print(cache.contains("b"));      // false
print(cache.capacity);           // 2
```

Iterating a cache yields entries from most recently used to least recently used.

## Trie

A `Trie<V>` is keyed only by `Text`. Prefixes that were never inserted are not keys, and traversal is deterministic ordinal order.

```vela
var words = Trie<Int>();
words.set("car", 3);
words.set("card", 4);
words.set("care", 5);

print(words.try_get("ca").has_value);          // use the Option pattern you prefer
print(words.keys_with_prefix("car").count);    // 3
print(words.longest_prefix("cardinal").value); // card
```

Use it for autocomplete, command vocabularies, routing vocabularies, and dictionary prefixes. Keys are compared as UTF-16 code units; normalize text first if your application requires a specific Unicode normalization form.

## UnionFind

`union` creates singleton sets for unknown elements, while `find` and `connected` never create elements implicitly.

```vela
var network = UnionFind<Text>();
network.union("a", "b");
network.union("b", "c");
network.union("d", "e");

print(network.connected("a", "c")); // true
print(network.set_count());         // 2 components
print(network.count);               // 5 elements
```

Union by size plus path compression keeps repeated connectivity checks almost constant-time.

## API conventions

- `.count` is the logical element count for each collection; `MultiMap` uses distinct keys, while `UnionFind` uses known elements.
- `.capacity` is available where capacity is semantically meaningful. On `LruCache`, it is the entry limit—not merely a storage hint.
- `reserve(n)` is a storage hint where supported. On `LruCache`, reserve can pre-size hash storage but never raises the entry limit.
- Map-like iteration supports both `for entry in map` and `for (key, value) in map`.
- Missing indexed keys raise a catchable Vela key failure with source context. Prefer `try_get` when absence is normal control flow.
- Hash-based keys and elements must satisfy Vela's hashable-type rules. Ordered collections require ordered key/element types.

The runnable [`collections-advanced.vela`](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/examples/collections-advanced.vela) example combines all five newer structures.
