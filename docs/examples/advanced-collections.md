---
title: Advanced collections
description: OrderedMap, MultiMap, LruCache, Trie, and UnionFind in one deterministic program.
---

# Advanced collections

From `examples/collections-advanced.vela`. Each section chooses the collection whose ordering or grouping rule matches the job instead of forcing the work through a list or hash map.

```vela
include vela.core;

fn main() -> Void {
    let menu = OrderedMap<Text, Int>();
    menu["build"] = 20;
    menu.set("test", 10);
    menu["build"] = 25;
    for (step, seconds) in menu {
        print(step);
        print(seconds);
    }

    let members = MultiMap<Text, Text>();
    members.add("admins", "Ada");
    members.add("admins", "Mira");
    members.add("guests", "Grace");
    print(members.count);
    print(members.value_count());
    print(members.get_all("admins").count);

    let cache = LruCache<Text, Int>(2);
    cache.set("a", 1);
    cache.set("b", 2);
    print(cache.try_get("a").value);
    cache.set("c", 3);
    print(cache.contains("b"));

    let words = Trie<Int>();
    words.set("car", 3);
    words.set("card", 4);
    words.set("care", 5);
    print(words.keys_with_prefix("car").count);
    print(words.longest_prefix("cardinal").value);

    let network = UnionFind<Text>();
    network.union("a", "b");
    network.union("b", "c");
    network.union("d", "e");
    print(network.connected("a", "c"));
    print(network.set_count());
}
```

Output:

```text
build
25
test
10
2
3
2
1
False
3
card
True
2
```

What to notice:

- Updating `build` does not move it after `test` in `OrderedMap`.
- `MultiMap.count` is distinct keys; `value_count()` is total values.
- Reading `a` makes `b` the least-recently-used cache entry.
- A Trie distinguishes an inserted key from a mere prefix such as `ca`.
- `UnionFind.set_count()` counts connected components, while `.count` counts elements.

Next: [dependency injection](/examples/dependency-injection).
