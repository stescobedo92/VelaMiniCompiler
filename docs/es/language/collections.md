---
title: "Colecciones"
description: "Elige estructuras según el orden de recorrido, las operaciones y los errores esperados."
---

# Colecciones

Las colecciones de Vela son tipos concretos del runtime. El orden de recorrido y el comportamiento ante errores forman parte de su contrato.

## Elegir una colección {#choosing-a-collection}

| Necesidad | Tipo | Orden de recorrido | Coste principal |
| --- | --- | --- | --- |
| Secuencia ampliable | `List<T>` o `Vector<T>` | Índice | Agregar O(1) amortizado, acceso O(1) |
| Longitud fija | `Array<T>` | Índice | Acceso O(1) |
| Valores únicos | `HashSet<T>` | Sin especificar | Agregar, buscar y borrar O(1) esperado |
| Búsqueda por clave | `HashMap<K, V>` | Sin especificar | Consulta y modificación O(1) esperado |
| Claves ordenadas | `SortedMap<K, V>` y `SortedSet<T>` | Ascendente | O(log n) |
| Orden de inserción | `OrderedMap<K, V>` | Primera inserción | Consulta y modificación O(1) esperado |
| Varios valores por clave | `MultiMap<K, V>` | Inserción de claves y después valores | Agregar O(1) esperado, búsqueda por grupo |
| Caché limitada | `LruCache<K, V>` | Del uso más reciente al más antiguo | Consulta, escritura y expulsión O(1) esperado |
| Prefijos | `Trie<V>` | Ordinal | Búsqueda e inserción O(longitud de clave) |
| FIFO o LIFO | `Queue<T>` y `Stack<T>` | Orden de servicio | Extremos O(1) amortizado |
| Búfer circular | `RingBuffer<T>` | Del más antiguo al nuevo | Extremos O(1) |
| Ambos extremos | `Deque<T>` y `LinkedList<T>` | Del frente al final | Extremos O(1) |
| Menor prioridad numérica primero | `PriorityQueue<T>` | Por prioridad | Inserción y extracción O(log n) |
| Componentes conexas | `UnionFind<T>` | Inserción | `find` y `union` casi O(1) amortizado |
| Productores y consumidores | `Channel<T>` | Entrega | Envíos con capacidad acotada o ilimitada |
| Pertenencia para índices enteros | `BitSet` | Índices activos ascendentes | Operaciones de palabra O(1) |

La clave de un mapa y el elemento de un conjunto necesitan igualdad: un número, `Text`, `Bool`, `Date`, `Instant`, `Uuid`, un registro, una enumeración, una estructura, un valor opcional, un `Result` o una tupla de ellos. En código genérico, declara el parámetro de tipo como `K: Equatable`. Sin esa restricción, el compilador produce `VEL3006`.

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

`list.copy()` devuelve una lista con los mismos elementos. `list.insert(index, value)` mueve los elementos desde esa posición un lugar a la derecha, y un índice igual a `count` añade el valor al final. `list.remove_at(index)` devuelve el elemento que quita. Ambas cuestan O(n) porque mueven los elementos siguientes, y un índice no válido falla con la ubicación de la llamada.

```vela
let steps = ["pack", "send"];
let changed = steps.copy();
changed.insert(0, "pay");
print(changed.remove_at(1)); // pack
print(steps.count);          // 2
```

::: info Desde Vela 0.8.0
Estas tres operaciones necesitan Vela 0.8.0 o posterior.
:::

## OrderedMap
Actualizar una clave conserva su posición. Borrarla y volver a insertarla la coloca al final.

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

Resulta útil para objetos JSON, menús, capas de configuración e informes en orden de presentación.

## MultiMap
`count` cuenta claves distintas y `value_count()` suma valores. `get_all` y `keys()` devuelven copias que puedes modificar sin alterar el mapa.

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

El recorrido entrega pares `(clave, valor)` por orden de aparición de la clave y de inserción de sus valores.

## LruCache
La capacidad debe ser positiva y limita las entradas. `set`, el acceso por índice y `try_get` actualizan el uso reciente. `contains` conserva el orden.

```vela
var cache = LruCache<Text, Int>(2);
cache.set("a", 1);
cache.set("b", 2);
print(cache.try_get("a").value); // "a" is now newest
cache.set("c", 3);               // evicts "b"
print(cache.contains("b"));      // false
print(cache.capacity);           // 2
```

El recorrido empieza por la entrada usada más recientemente.

## Trie
Las claves son `Text`. Un prefijo solo es clave si se insertó. El recorrido sigue un orden ordinal determinista.

```vela
var words = Trie<Int>();
words.set("car", 3);
words.set("card", 4);
words.set("care", 5);

print(words.try_get("ca").has_value);          // use the Option pattern you prefer
print(words.keys_with_prefix("car").count);    // 3
print(words.longest_prefix("cardinal").value); // card
```

Úsalo en autocompletado, comandos, rutas y diccionarios. La comparación usa unidades UTF-16. Normaliza el texto previamente si tu aplicación exige una forma Unicode concreta.

## UnionFind
`union` crea conjuntos individuales para elementos nuevos. `find` y `connected` solo consultan los existentes.

```vela
var network = UnionFind<Text>();
network.union("a", "b");
network.union("b", "c");
network.union("d", "e");

print(network.connected("a", "c")); // true
print(network.set_count());         // 2 components
print(network.count);               // 5 elements
```

La unión por tamaño y la compresión de caminos permiten consultas repetidas en tiempo casi constante.

## Convenciones {#api-conventions}

- `.count` mide elementos lógicos, claves distintas en `MultiMap` y elementos conocidos en `UnionFind`.
- `.capacity` existe cuando la capacidad es relevante. En `LruCache` limita las entradas.
- `reserve(n)` sugiere una reserva interna y conserva el límite de una caché LRU.
- Los mapas admiten `for entry in map` y `for (key, value) in map`.
- Acceder por índice a una clave ausente genera un error capturable con ubicación. Usa `try_get` si la ausencia es normal.
- Las claves o elementos de las tablas hash deben admitir hash. Las colecciones ordenadas exigen tipos ordenables.

El [programa de colecciones avanzadas](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/examples/collections-advanced.vela) combina estas cinco estructuras.
