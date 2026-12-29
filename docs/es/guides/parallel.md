---
title: Usar varios núcleos
description: Bucles, sumas y ordenaciones que usan todos los núcleos del procesador, y los errores que el compilador encuentra en ellos.
---

# Usar varios núcleos

::: info Desde Vela 0.10.0
`vela.core.parallel` reparte un cálculo entre los núcleos del procesador. Para esperar a la red, a una base de datos o a otras tareas, usa la [concurrencia estructurada](./concurrency).
:::

```vela
include vela.core.parallel;

fn main() -> Void {
    let squares = parallel.map(0..1000, fn(i: Int) -> Int { return i * i; });
    print(parallel.sum(squares, fn(value: Int) -> Int { return value; }));
}
```

Salida: `332833500`.

Las iteraciones se ejecutan a la vez y en cualquier orden. La llamada termina cuando han acabado todas, así que la línea siguiente ve todos los resultados. El compilador rechaza un bucle cuyas iteraciones podrían estorbarse.

## Funciones {#functions}

`items` es un rango, un `Array` o una `List`.

| Función | Qué hace |
| --- | --- |
| `for_each(items, work)` | Llama a la función con cada elemento |
| `map(items, work)` | Devuelve los resultados en el orden de los elementos: una `List` para una lista, y un `Array` para un rango o un array |
| `sum(items, work)` | Suma los resultados, que son números. Un total que no cabe lanza `VelaOverflowException` |
| `reduce(items, start, work, join)` | Une los resultados con una función, en el orden de los elementos |
| `sort(items)` | Ordena una `List` o un `Array` de números, textos, fechas o instantes |
| `sort_by(list, key)` | Ordena una lista por el valor que la función da para cada elemento |
| `sort_with(list, compare)` | Ordena una lista con una función que compara dos elementos, como `list.sort_with` |
| `cores()` | Cuántos núcleos puede usar el programa |

Las tres ordenaciones dan el mismo resultado que `sort`, `sort_by` y `sort_with` de una lista. Los elementos iguales conservan su orden.

En `reduce`, `join` debe dar el mismo resultado cuando las partes se agrupan de otra manera, como el mayor de dos números o la unión de dos textos. `start` es un valor que no cambia nada: 0 para una suma y un texto vacío para un texto.

## Un programa completo {#example}

Este programa crea 200.000 ventas, las suma, busca las mejores tiendas y suaviza una imagen.

```powershell
vela run examples/parallel-report.vela
```

<<< @/../examples/parallel-report.vela{vela}

```text
200000 sales, 1009922866 cents, the largest one is 9999
shop 0: 33335 sales, 168229952 cents
shop 2: 33335 sales, 168335448 cents
shop 3: 33335 sales, 168367961 cents
shop 5: 33335 sales, 168383823 cents
shop 1: 33330 sales, 168252330 cents
shop 4: 33330 sales, 168353352 cents
387684
```

## Qué puede cambiar una iteración {#rules}

Una iteración puede cambiar sus propias variables, los objetos que crea y **su propio elemento** de un array o de una lista. Todas las iteraciones pueden leer lo que ninguna cambia.

`result[i]` es el elemento propio de la iteración `i`. También lo son `result[i + 1]` y `result[y * width + x]`, con `x` en `0..width`, porque dos iteraciones nunca escriben el mismo.

Todo lo demás es un error antes de ejecutar el programa:

```text
error VEL3054: All the iterations share 'total' and run at the same time, so this function cannot change it.
 5 |     parallel.for_each(0..prices.length, fn(i: Int) -> Void { total += prices[i]; });
   |                                                              ^~~~~
  = help: Return a value from each iteration, and join them with 'parallel.sum' or 'parallel.reduce'.
```

| En lugar de | Escribe |
| --- | --- |
| `total += prices[i]` | `let total = parallel.sum(0..n, fn(i: Int) -> Int { return prices[i]; });` |
| `names.append(name_of(i))` | `let names = parallel.map(0..n, name_of);` |
| `result[i] = result[i - 1] + prices[i]` | Un bucle normal, porque cada iteración necesita la anterior |
| `result[i % 10] += prices[i]` | Un bucle sobre los diez resultados, donde cada uno suma sus propios precios |

El compilador sigue las funciones que llama el bucle, también cuando cambian un parámetro. Un mutex no hace válido un cambio de `total`. Para ese trabajo, usa las [tareas de un grupo](./concurrency#share-data).

El compilador también mira dentro de los tipos de los valores que comparten las iteraciones. Un valor que contiene más de 1.024 tipos genéricos distintos, como opciones y tuplas, o más de 64 niveles de argumentos de tipo, cuenta como uno que puede cambiar.

### Dos nombres para un objeto {#same-object}

Una lista puede contener dos veces el mismo objeto, y eso solo se sabe cuando el programa se ejecuta. Si el bucle cambia los objetos de una lista, el programa busca los repetidos antes de la primera iteración:

```text
The elements 1 and 3 of 'rows' are the same object. Two iterations of the loop change it at the same time.
```

Este fallo es una `VelaConcurrencyException`, y el bucle no ha cambiado nada. El programa también compara la lista con las otras variables que usa el bucle.

Compara todos los objetos en colecciones de hasta 1.024 elementos. En una más larga solo compara cada objeto con el siguiente, porque mirarlos todos podría tardar más que el bucle. Nunca busca un objeto que está dentro de un elemento. En estos dos casos, tu programa debe dar a cada iteración sus propios objetos.

## Fallos y cancelación {#failures}

- Cuando falla una iteración, el bucle lanza el fallo de la **primera** en el orden de los elementos, como un bucle normal. Algunas iteraciones posteriores pueden haberse ejecutado.
- El último argumento de `for_each`, `map`, `sum` y `reduce` puede ser una `Cancellation` de [`vela.concurrent`](./concurrency). Después de `cancel` no empieza ninguna otra parte del bucle. Si quedaba alguna, el bucle lanza `VelaCancellationException`.

## Orden y números reales {#order}

- Los resultados tienen el orden de los elementos. Las líneas que imprimen las iteraciones, no.
- Una suma de `Double` o `Float` puede diferir en los últimos dígitos de la de un bucle normal, porque los números se suman por grupos. Siempre es la misma en cada ejecución y con cualquier número de núcleos.

## Cuándo es más rápido {#speed}

Tiempo en milisegundos del [programa de prueba](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/benchmarks/parallel/parallel.vela), en un Intel i9-12900K con Windows 11. Tiene 8 núcleos rápidos, 8 lentos y 24 hilos. Cada número es el menor de 28 ejecuciones.

| Prueba | Bucle normal | 8 núcleos rápidos | Todos los núcleos |
| --- | ---: | ---: | ---: |
| Mandelbrot de 1000 × 1000 | 31,4 | 4,2 | 2,5 |
| Dos matrices de 512 × 512 | 16,6 | 3,8 | 3,2 |
| Norma espectral, 40 bucles de 1000 filas | 58,8 | 8,9 | 7,6 |
| `sort` de 2.000.000 de `Int` | 11,3 | 2,7 | 2,3 |
| `sort_with` de 500.000 registros | 9,9 | 1,6 | 1,3 |

- **Úsalo en el bucle exterior.** Empezar un bucle cuesta alrededor de un microsegundo. Un bucle de ocho sumas es mucho más lento de esta forma.
- **No pide más núcleos de los que necesita.** Un bucle que tarda menos de unos 10 microsegundos se queda en uno o dos hilos, y `sort` usa un núcleo para menos de 32.768 números.
- **La memoria tiene un límite.** Una iteración que solo copia datos espera a la memoria, no al procesador.
- **Un bucle puede estar dentro de otro.** Comparten los mismos hilos, así que un servidor HTTP puede usarlos en una ruta.
