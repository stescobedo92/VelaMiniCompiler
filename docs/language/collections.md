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
