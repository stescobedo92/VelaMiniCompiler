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

## Tipos con orden {#order}

`sort`, `binary_search`, la clave de `sort_by`, `SortedMap`, `SortedSet` y `PriorityQueue` necesitan un tipo con orden: un número, `Text`, `Bool`, `Date`, `Instant` o una enumeración sin datos. El texto se compara por sus códigos UTF-16, así que `"Z"` va antes que `"a"` en todos los equipos. Una enumeración sigue el orden de su declaración. En código genérico, declara el parámetro de tipo como `T: Comparable`. Sin un orden, el compilador produce `VEL3006`.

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

### Ordenar, buscar y transformar {#list-operations}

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

| Método | Resultado | Notas |
| --- | --- | --- |
| `sort()` | | El menor primero. El tipo necesita un [orden](#order) |
| `sort_by(key)` | | Llama a `key` una vez por elemento. Las claves iguales conservan su orden |
| `sort_with(compare)` | | `compare` devuelve un número negativo, 0 o un número positivo. Los elementos iguales conservan su orden |
| `reverse()` | | |
| `append_all(other)` | | Añade los elementos de una `List` o un `Array` |
| `contains(value)` | `Bool` | Compara como `==` |
| `index_of(value)` | `Int?` | El primer elemento igual |
| `binary_search(value)` | `Int?` | El primer elemento igual de una lista ya ordenada, en O(log n) |
| `first()`, `last()` | `T?` | Sin valor cuando la lista está vacía |
| `is_empty` | `Bool` | Un valor como `count`, sin paréntesis. Lo tienen todas las colecciones con `count` |
| `slice(start, count)` | `List<T>` | Una copia de una parte |
| `map(function)` | `List<R>` | Los resultados de la función |
| `filter(function)` | `List<T>` | Los elementos para los que la función devuelve `true` |
| `any(function)`, `all(function)` | `Bool` | Terminan en el primer elemento que decide el resultado. Con una lista vacía, `any` es `false` y `all` es `true` |
| `sum()` | `T` | Solo para números. La suma de una lista vacía es 0 |

Una parte fuera de la lista, una suma que no cabe en su tipo y un fallo de tu función llegan a `catch VelaRuntimeException`. `sort_by` y `sort_with` dejan la lista como estaba cuando la función falla.

Una función que recibe los elementos no puede cambiar la lista. El método falla entonces con `VelaConcurrencyException`. Un bucle `for` tiene la misma regla: `sort`, `reverse` y `append_all` cambian la lista, así que no los uses sobre la lista que recorre el bucle.

::: info Desde Vela 0.9.0
Los métodos de esta sección y de las dos siguientes necesitan Vela 0.9.0 o posterior.
:::

## Array

`array.sort()`, `array.fill(value)`, `array.reverse()`, `array.contains(value)` y `array.index_of(value)` funcionan como los de una lista. `array.copy()` devuelve un arreglo de la misma longitud. `sort` falla cuando un elemento de `Text`, o de otro tipo sin valor predeterminado, nunca se asignó.

```vela
let slots = Array<Int>(4);
slots.fill(7);
slots[2] = 1;
slots.sort();
print(slots[0]); // 1
```

## Almacenamiento compartido e instantáneas {#storage}

`Slice<T>` ofrece una ventana sobre un `Array<T>`. Sus índices empiezan en cero. La ventana y el arreglo ven los cambios en las mismas celdas. El método `slice` de una lista sigue haciendo una copia.

```vela
let prices = Array<Int>(4);
let items = ColumnarTable<Int>(4);
items.put("price", prices);
let last = Slice<Int>(items.column("price"), 2, 2);
last.set(0, 12);
print(prices[2]); // 12
```

| Constructor | Contenido y operaciones |
| --- | --- |
| `ColumnarTable<T>(rows)` | Cada `put(name, array)` añade o reemplaza una columna de exactamente `rows` elementos. `column(name)` devuelve el arreglo compartido. Los nombres distinguen mayúsculas de minúsculas. |
| `SmallList<T>()` | `append` guarda los cuatro primeros elementos dentro de la lista y los pasa a un búfer ampliable al añadir el quinto. Lee por índice o con `get(i)`. |
| `FrozenMap<K, V>(map)` | Copia superficial de un `HashMap`. Lee con `contains(key)`, `get_or(key, fallback)` o `[key]`. Su hash no usa una semilla, así que no lo uses con claves que elija un cliente que no es de confianza. Reemplazar un valor en el original deja intacta la copia. |
| `FrozenSet<T>(set)` | Instantánea de los elementos de un `HashSet`. Usa `contains(value)`. Como `FrozenMap`, es solo para valores de confianza. |
| `CsrGraph(rows)` | Copia una lista de listas de adyacencia. `degree(v)` cuenta las aristas salientes y `neighbor(v, i)` lee el destino en orden de inserción. Cada destino debe ser un vértice existente. |
| `Matrix<T>(rows, columns)` | Celdas contiguas por filas. Usa `get(r, c)` y `set(r, c, value)`. Para `Double`, `a.multiply(b)` requiere tantas columnas en `a` como filas en `b` y devuelve una matriz nueva. |
| `Tensor<T>(shape)` | Copia la lista de dimensiones. Proporciona un índice por dimensión a `get(indices)` o `set(indices, value)`. |

En un grafo, `count` indica el número de vértices. En una tabla indica el número de filas y en una matriz o tensor el total de celdas. Los índices empiezan en cero. La [guía de rendimiento](../guides/performance-tuning) explica cómo comparar estas opciones.

## Mapas y conjuntos {#maps-and-sets}

`HashMap`, `SortedMap` y `OrderedMap` tienen `keys()`, `values()` y `get_or(key, fallback)`. Las dos listas son copias en el orden de recorrido del mapa. `HashSet` tiene `union`, `intersect` y `except`, que devuelven un conjunto nuevo.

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

## Valores que pueden faltar {#value-or}

Un valor opcional tiene `value_or(fallback)`. Un `Result` tiene `value_or(fallback)` e `is_ok`. El programa calcula siempre el valor alternativo, también cuando no hace falta. Si es costoso, comprueba antes `has_value` o `is_ok`.

```vela
let port = text.try_parse_int(env.get_or("PORT", "")).value_or(8080);
```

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
