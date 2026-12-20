---
title: "Colecciones avanzadas"
description: "Elige una colección según el orden y la agrupación que requiere el programa."
---

# Colecciones avanzadas

El programa `examples/collections-advanced.vela` aplica una estructura distinta a cada necesidad de ordenación y agrupación.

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

La salida permite comprobar cinco propiedades.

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

- Actualizar `build` en `OrderedMap` conserva su posición anterior a `test`.
- `MultiMap.count` cuenta claves distintas y `value_count()` suma todos los valores.
- Tras leer `a`, la entrada menos reciente de la caché es `b`.
- Un Trie distingue la clave insertada de un prefijo como `ca`.
- `UnionFind.set_count()` cuenta componentes conectados y `.count` cuenta elementos.

Siguiente paso · [Inyección de dependencias](/es/examples/dependency-injection).
