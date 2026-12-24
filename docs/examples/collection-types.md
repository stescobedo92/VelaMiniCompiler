---
title: "Choosing collections by behavior"
description: "Compare ordering, duplicate keys, eviction, prefix lookup and connected components using runnable programs."
---

# Choosing collections by behavior

Run these programs from the [0.12.0 source directory](./#setup). The first two checks below distinguish how data is stored from how it is retrieved.

## Index, queue or stack {#basic}

~~~powershell
vela run examples/collections.vela
$LASTEXITCODE
~~~

<<< @/../examples/collections.vela

The queue removes `5` and the stack removes `8`. The final two lines are `9` and `11` because the first vector slot was replaced. **Exit code 2 is intentional.** The program returns `values.count`. To use it as a passing CI test, replace that line in your copy with the following pair.

~~~vela
assert values.count == 2;
return 0;
~~~

## Sort keys or prioritize work {#ordered}

~~~sh
vela run examples/collections-extended.vela
~~~

<<< @/../examples/collections-extended.vela

| Operation | Expected result |
| --- | --- |
| `SortedMap` / `SortedSet` | First key `ada`, then levels in order `10, 20, 30` |
| `Deque` | Removing `a` leaves `c` at the back and two entries |
| `PriorityQueue` | Pop `1`, peek `3` without removing it |
| `LinkedList` | Removing `edit` leaves `open` and `save` |

## Cache, search and group {#lookup}

~~~sh
vela run examples/collections-advanced.vela
~~~

<<< @/../examples/collections-advanced.vela

Updating `build` changes its duration to `25` while retaining its position. The multimap holds two keys and three values. Reading `a` makes `b` the next cache eviction. The longest prefix of `cardinal` is `card`. The graph ends with two components. Add `network.union("c", "d");` before the last print and check that only one remains.

See the [collection reference](../language/collections) for method names and [nested JSON](./data-formats) for lists of records.
