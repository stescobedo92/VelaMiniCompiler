---
title: Medir y mejorar el rendimiento
description: Perfila una aplicación de Vela, elige la capacidad de listas y mapas y compara la latencia, el tiempo de CPU, la memoria y la recolección de basura con la misma carga.
---

# Medir y mejorar el rendimiento

Imagina que un informe cuenta 100 000 visitas a 500 tiendas. Una lista que guarda cada visita necesita espacio para 100 000 elementos. Un mapa que cuenta las visitas por tienda solo necesita espacio para 500 claves. Si el informe solo necesita los totales, puedes prescindir de la lista.

Empieza con una pregunta que puedas comprobar, por ejemplo: «¿Reservar espacio para el mapa reduce el tiempo de los lotes más lentos sin aumentar el pico de memoria?». Guarda los datos de entrada y el resultado esperado junto con la prueba.

## Leer el perfil de una aplicación {#profile}

Desde la [raíz del repositorio](../examples/#setup), ejecuta:

```console
vela --version
vela profile benchmarks/languages/vela -- words
```

`vela profile` acepta un archivo o un paquete de aplicación. Todo lo que sigue a `--` pasa al programa. Aquí `words` elige la prueba que cuenta un millón de palabras entre un máximo de 5000 textos distintos. El programa ejecuta esa prueba cinco veces y muestra su mejor tiempo. El perfil abarca las cinco llamadas.

| Campo | Qué mide |
| --- | --- |
| `Compile` | Tiempo que dedica el compilador de Vela al código de entrada |
| `Build` | Preparación del programa ejecutable, incluida la compilación con el SDK cuando hace falta. Comprueba si se usó la caché |
| `Run` | Tiempo transcurrido desde que se lanza el proceso hijo hasta que termina, incluidos el arranque y las esperas |
| `CPU` | Tiempo de procesador que consumen entre todos los hilos del proceso hijo, cuando está disponible |
| `Peak RSS` | Máximo de memoria residente del proceso hijo en bytes, cuando está disponible |

Al terminar el programa normalmente, busca en la salida de error las líneas que empiezan por `[profile]`. Cada una indica el nombre de una función, `calls` e `inclusive_ms`, en orden descendente de tiempo total. Divide `inclusive_ms` entre `calls` para obtener la media por llamada. Para calcular un percentil necesitas las muestras individuales.

Si `main` pasa 80 ms en `load` y 20 ms en otras tareas, las dos filas pueden indicar 100 y 80 ms para un trabajo que duró 100 ms. Las llamadas anidadas, la recursión y las tareas concurrentes pueden contar varias veces el mismo intervalo. Una función asíncrona también cuenta el tiempo que pasa en espera. Si `Run` es largo y `CPU` es bajo, conviene investigar las esperas. Con varios hilos ocupados, `CPU` puede superar a `Run`.

El perfil añade trabajo al entrar y salir de cada función. Úsalo para decidir dónde investigar y luego mide la aplicación sin él en el [modo de publicación](./targets) que usas en producción.

### Relacionar las mediciones con las decisiones del compilador {#decisions}

```console
vela profile benchmarks/languages/vela --cpu --memory --gc --flamegraph stacks.txt --profile-generate calls.txt -- words
vela analyze --performance benchmarks/languages/vela --memory-budget 1048576 --profile-use calls.txt
vela build benchmarks/languages/vela --profile-use calls.txt --optimization-report --output out
```

`--memory` añade los bytes asignados en el hilo actual, incluidas las llamadas anidadas. Las funciones asíncronas muestran `n/a` porque pueden cambiar de hilo. `--cpu` mide todo el proceso durante cada llamada, incluidos otros hilos activos. `--flamegraph` guarda las pilas síncronas en formato plegado con el tiempo exclusivo en pulsos del cronómetro. Una línea como `main;count_visits 120` atribuye 120 pulsos a `count_visits` dentro de `main`.

`--profile-generate` guarda el recuento de llamadas. A partir de 1000 llamadas, `--profile-use` amplía el límite de tamaño para sugerir la expansión de funciones aptas que solo devuelven una expresión o un `match`. El runtime toma la decisión final. Vuelve a generar el perfil si cambian los nombres o la carga. Los perfiles de llamadas y los archivos de referencia de `vela bench` admiten hasta 4 MiB.

Un bucle también expande las llamadas a funciones y métodos cortos de varias sentencias, como uno que suma a dos campos. La función puede tener declaraciones, asignaciones, `if`, `return` y llamadas, hasta 60 nodos de sintaxis, que son 11 sentencias como `self.total += value;`. No puede tener `await`, lambdas, `match`, listas ni textos con valores, y solo puede llamar a otra función. Una función sin bucles a la que llama un bucle también expande sus llamadas a funciones de hasta 30 nodos. En los programas medidos, un bucle que sobre todo llama a uno de estos métodos tarda entre un 5 % y un 50 % menos, y uno con más trabajo cambia poco.

Estas llamadas no se expanden:

- En una función que puede llamarse a sí misma, para que su marco de pila siga siendo pequeño.
- Cuando la función que tiene el bucle pasaría de 1500 nodos. Los bucles más profundos y las funciones más cortas van primero.
- Cuando la función elige entre dos valores, como hace `if odd { x = x ^ mask; }`, o `match`, `value_or`, y `math.min`, `math.max` y `math.clamp` con números enteros, también en una función a la que llama. No es una elección si uno de los lados escribe en un campo, o lee o escribe un elemento, como hace `text.code_at`. El compilador nativo escribe la elección sin saltos, pero no dentro de un bucle, donde un salto difícil de predecir tarda más que la llamada.
- Cuando la función que tiene el bucle tiene otro más profundo que no llama a ninguna función de este tipo, o uno igual de profundo que además lee elementos o usa un `BitSet`, `SmallList`, `SortedMap`, `SortedSet`, `PriorityQueue` o `TextBuilder`, o uno igual de profundo que viene después y usa otra colección, como un `List`. El compilador nativo haría peor ese bucle, por ejemplo con comprobaciones que quita en otro caso.
- Cuando un bucle de la misma función, igual de profundo o más, usa un `Queue`, `Stack`, `Deque` o `RingBuffer`. Cada operación pasaría a ser una llamada.
- Con `--optimize size`.

Pasa el otro bucle a su propia función para que las llamadas se expandan. Un bucle que llena un `List` antes del que tiene las llamadas puede tardar más, porque menos variables suyas quedan en registros. En el peor caso medido, una función que además crea el objeto con los métodos tardó un 20 % más en total. Si la lista se llena en su propia función, no ocurre.

`--optimization-report` indica los cambios aplicados y su ubicación. Añade `--explain` para ver los descartes o ejecuta `analyze --performance` para consultar ambos sin publicar. `--memory-budget` avisa de reservas individuales de listas y arreglos numéricos o booleanos cuyo tamaño puede calcular el compilador. Multiplica las plazas por el tamaño del elemento antes de compactar y excluye las cabeceras. No limita la memoria del proceso ni suma todas las reservas.

## Elegir una capacidad {#capacity}

| Colección | Qué debes estimar | Ejemplo |
| --- | --- | --- |
| `List<Int>` | Elementos presentes a la vez, incluidos los repetidos | `List<Int>(100000)` para una entrada por visita |
| `HashMap<Int, Int>` | Claves distintas presentes a la vez | `HashMap<Int, Int>(500)` para un contador por tienda |
| `Array<Int>` | Longitud fija si necesitas posiciones con índice desde el principio | `Array<Int>(500)` para tiendas numeradas del 0 al 499 |

La lista y el mapa empiezan con `count == 0`. La capacidad es un `Int` no negativo. Deja espacio para crecer y no fija un límite superior. Usa `append` antes de leer o escribir por índice un elemento nuevo de la lista. Al escribir por segunda vez en la misma clave del mapa, se reemplaza su valor y `count` sigue igual.

Si conoces la estimación más tarde, llama a `visits.reserve(100000)` o `counts.reserve(500)` una vez antes del lote. El argumento es la **capacidad total mínima**: si hay 80 elementos y llegarán 20 más, pide 100. `reserve` conserva el contenido y nunca reduce la capacidad. Una lista ofrece `capacity`; para saber cuántas claves contiene un `HashMap`, consulta `count`.

Al crecer, una lista puede copiar sus elementos. Llamar a `reserve` para un elemento más en cada vuelta puede repetir esa copia. Si un filtro conserva pocas filas, prueba con el tamaño habitual de la salida o deja que la lista crezca. Pon un límite a las estimaciones que vengan de peticiones o archivos: una reserva grande ocupa memoria aunque lleguen pocos elementos.

### Cuándo reserva espacio el compilador {#automatic-capacity}

Con las optimizaciones activadas, el compilador puede reservar espacio si a una colección vacía recién creada le sigue un bucle de rango sin paso explícito y con un número conocido de entre 16 y 2 097 152 iteraciones. Busca una sola operación incondicional `lista.append(valor)`, `mapa[i] = valor` o `conjunto.add(i)` por vuelta, donde `i` es el índice del bucle. Un filtro, una salida anticipada o una lectura de la colección dentro del bucle impiden esta optimización. La lista conserva la capacidad que habría alcanzado al crecer normalmente.

En un `HashMap<Int, Int>`, un bucle que actualiza una clave a partir de su valor anterior y después asigna `mapa[clave] = i` también puede usar el número de iteraciones como límite superior. Si se repiten claves, puede quedar espacio sin usar. Si esperas muchas repeticiones, pasa tu estimación al constructor. Busca `Reserved` en la salida de `--optimization-report` y `Capacity unknown` en la de `--explain`.

## Quedarse con el número menor o mayor en un bucle {#choices}

Los caminos más cortos, las tablas de mejores precios y el menor número de cada columna tienen el mismo bucle: calcula un número y lo guarda si es mejor que el que había. El compilador calcula varios elementos de ese bucle a la vez:

```vela
fn lower(best: Array<Int>, before: Array<Int>, cost: Int) -> Void {
    for i in 0..best.length {
        let candidate = before[i] + cost;
        if candidate < best[i] {
            best[i] = candidate;
        }
    }
}
```

Se escribe como siempre, con `if` y `else` o con `math.min` y `math.max`. Un desbordamiento o un índice incorrecto da el mismo mensaje, en la misma vuelta, y deja los mismos elementos en el arreglo.

| Parte | Qué necesita el bucle |
| --- | --- |
| Cabecera | Un `for` sobre un rango, o un `while` cuya última instrucción suma o resta 1. El índice va de uno en uno, hacia arriba o hacia abajo, durante al menos 12 vueltas. Un cuerpo que usa muchas colecciones o hace poco con ellas necesita más: uno que escribe en seis arreglos necesita unas 200 |
| Elementos | `Array` o `List` de `Int`, `Long`, `Float` o `Double`, y el mismo tipo en todo el cuerpo |
| Índices | Avanzan un elemento en cada vuelta, como `i`, `i - length` o `row * width + i` |
| Cuerpo | `let`, `var`, `if`, `else` y asignaciones a elementos. Con números reales, también `*` y `/`, y con `Double`, además, `math.sqrt` |

Algunos bucles se ejecutan como antes, elemento a elemento:

- Una vuelta necesita el resultado de alguna de las pocas anteriores, como en `row[i] = math.min(row[i], row[i - 1])`. Más de 16 vueltas antes siempre es bastante lejos, y 8 o 16 suelen serlo. Cuando la distancia es una variable, o los dos arreglos pueden ser el mismo, el programa la mira al ejecutarse.
- El cuerpo llama a otra función, escribe en pantalla o tiene un `break`, o la condición del `while` es más que una comparación.
- Un `if` protege más trabajo del que el bucle hace fuera de él. Todos los elementos pagarían un trabajo que quizá necesiten pocos, como en `if active[i] > 0.0 { speed[i] = math.sqrt(energy[i]); }`.
- El cuerpo solo copia elementos, sin comparar ni operar.
- El bucle viene después de un arreglo que tiene otra optimización en la misma función: un `Array<Bool>` con [un bit por elemento](#bool-arrays), o un `Array<Int>` con esas mismas condiciones cuya longitud es un número de 16.384 o menos, como `Array<Int>(256)`.

Un bucle que escribe en varios arreglos bajo una condición suele tardar entre el 30 % y el 60 % de lo que tardaba cuando nadie puede adivinar la condición. Cuando la condición se repite cada pocas vueltas, el procesador la adivina, y el bucle puede tardar hasta 1,8 veces lo que tardaba. Con `--cpu x86-64-v3`, un bucle sobre `Int` o `Double` apenas pierde, porque una sola instrucción escribe los elementos elegidos.

Un bucle que compara números `Long` necesita [`--cpu x86-64-v3`](./targets#native-options), porque sin esa opción el procesador solo compara dos a la vez. Busca `Chose the values` en la salida de `--optimization-report`, que también dice cuándo un bucle necesita esa opción.

## Marcar posiciones en un arreglo de Bool {#bool-arrays}

Un `Array<Bool>` guardado en un `let` que solo usas por índice o con `length` puede ocupar un bit por elemento en lugar de un byte. La función debe crearlo fuera de sus bucles, y no puede devolverlo, pasarlo a otra función ni contener una lambda. Si la longitud es constante, debe ser de 1024 o más.

En ese arreglo, el compilador sustituye los bucles que solo escriben un valor a distancias regulares, como estos tres:

```vela
for j in (i * i)..=n step i { composite[j] = true; }
for y in 0..height { cells[y * width + x] = alive; }
while j <= n { composite[j] = true; j += i; }
```

El bucle también puede ir hacia atrás, con un paso negativo, un índice como `n - 1 - i` o `j -= i`. El programa comprueba los límites una sola vez y cambia muchos elementos a la vez si la distancia es menor de 64 y el bucle es largo. Los bucles de 16 vueltas o menos se ejecutan como antes. También los que se saldrían del arreglo, que fallan en la misma vuelta. El valor puede ser `true`, `false` o una variable. Otra instrucción en el cuerpo, un valor calculado o un índice como `j * j` impiden esta optimización. Busca `Packed` y `Filled` en la salida de `--optimization-report`.

## Multiplicar para elevar al cuadrado {#squares}

`x * x` es una sola multiplicación. `math.pow(x, 2.0)` llama a una función que admite cualquier exponente y tarda unas 25 veces más. El compilador no sustituye una por la otra porque puede cambiar la última cifra: fue distinta en 7 de cada 10 000 números en Linux y en 4 en Windows. `x * x` siempre da el `Double` más cercano al cuadrado exacto. Si el cuadrado no cabe en un `Double`, las dos fallan. Lo mismo vale para `x * x * x`, que redondea dos veces, si tu programa admite otra última cifra.

## Medir cada lote por separado {#example}

Guarda este programa como `visits.vela`. Mide la creación y el llenado de ambas colecciones. La medición con el [reloj monotónico](./date-and-time#elapsed) termina antes de las comprobaciones. Tras el último lote, el programa imprime las muestras en microsegundos y después las ordena para el resumen.

```vela
include vela.core.time as time;

fn count_visits() -> HashMap<Int, Int> {
    let visits = List<Int>(100000);
    for i in 0..100000 {
        visits.append(i % 500);
    }

    let counts = HashMap<Int, Int>();
    counts.reserve(500);
    for shop in visits {
        counts[shop] = counts.get_or(shop, 0) + 1;
    }
    return counts;
}

fn main() -> Void {
    let samples = List<Long>(100);
    for i in 0..105 {
        let start = time.monotonic_ticks();
        let counts = count_visits();
        let elapsed = time.elapsed_microseconds(start, time.monotonic_ticks());
        assert counts.count == 500;
        for shop in 0..500 {
            assert counts[shop] == 200;
        }
        if i >= 5 {
            samples.append(elapsed);
        }
    }

    for sample in samples {
        print(sample);
    }
    samples.sort();
    let median = (Double(samples[49]) + Double(samples[50])) / 2.0;
    print($"median_us={median} p95_us={samples[94]} max_us={samples[99]}");
}
```

```console
vela profile visits.vela
vela build visits.vela --mode framework-dependent --output out
```

Ejecuta `out\visits.exe` en Windows o `./out/visits` en Linux y macOS. Cada tienda debe tener 200 visitas. Los cinco primeros lotes sirven de calentamiento. El perfil los incluye en las 105 llamadas a `count_visits`; el resumen usa los 100 restantes.

Para **A**, quita solo `counts.reserve(500);`. Para **B**, conserva esa línea. Compila cada versión en un directorio distinto. Para probar después la lista, deja el mapa igual y compara `List<Int>()` con `List<Int>(100000)`. Prueba también un lote pequeño y otra proporción de claves repetidas, ajustando las comprobaciones a cada caso.

## Evitar copias innecesarias {#copies}

- Si las visitas llegan de una en una y solo importan los totales, actualiza `counts` al leer cada visita. `get_or(shop, 0)` aporta el cero inicial. `counts[shop] += 1` exige que la clave exista.
- Recorre el mapa con `for (shop, visits) in counts` cuando necesites ambos campos. [`keys()` y `values()`](../language/collections#maps-and-sets) crean una lista cada uno. Conserva una copia si necesitas el estado de un momento concreto o quieres ordenar las claves. `HashMap` no garantiza el orden de recorrido.
- [`copy()` y `slice(start, count)`](../language/collections#list) copian elementos. Si solo vas a leer, recorre la lista original o los índices que necesites. `filter` y `map` también devuelven listas. Para calcular un único total, prueba un bucle que filtre y sume.
- `clear()` vacía una lista y conserva su capacidad. Reutilízala entre lotes solo si nadie necesita ya el contenido anterior. Un solo lote grande puede dejar un búfer grande en memoria mientras exista la lista.

## Guardar una tabla en un solo arreglo {#tables}

Una tabla con `width` columnas cabe en un `Array`, con cada celda en `row * width + column`:

```vela
fn blur(table: Array<Int>, result: Array<Int>, rows: Int, width: Int) -> Void {
    for row in 1..rows - 1 {
        for column in 1..width - 1 {
            let cell = row * width + column;
            let around = table[cell - width] + table[cell - 1] + table[cell + 1] + table[cell + width];
            result[cell] = (table[cell] * 4 + around) / 8;
        }
    }
}
```

Todos los índices se comprueban. En un bucle como el interior, donde cada vuelta cambia los índices en la misma cantidad, el programa comprueba el primero y el último antes de empezar y después usa las celdas directamente. Si alguno de los dos no existe, comprueba cada celda como siempre, y falla en la misma y con el mismo mensaje.

- Funciona en un bucle que no tiene otro dentro: un `for` sobre un rango de `Int`, o un `while` cuya condición limita una variable que solo crece o solo disminuye, como en `while j >= 0 && values[j] > x`. La cantidad tiene que ser un número escrito en el código, como en `j -= 1`.
- El arreglo tiene números o `Bool`, o es una tabla hecha con filas así: [míralo más abajo](#rows). Es una variable o un parámetro, y el bucle no le asigna otro arreglo. Si es un campo, dale un nombre antes del bucle: `let cells = grid.cells;`. Haz lo mismo con un campo, o con el `count` de una lista, que aparece en el índice o en la condición de un `while`: `let width = grid.width;`. Un `List` comprueba cada índice.
- El índice se calcula con `+`, `-` y `*`, y en él solo cambia la variable del bucle. En `values[order[i]]`, solo `order[i]` se comprueba antes del bucle.
- Una condición limita las celdas que protege: `if column > 0 { total += table[cell - 1]; }` no necesita la celda anterior a la primera.
- Recorre las celdas de una fila en el bucle interior. Están juntas en la memoria, y las de una columna no.
- Pon el bucle en una función que reciba la tabla. Una `async fn` comprueba cada índice. Un `Array<Bool>` con [un bit por elemento](#bool-arrays), o un `Array<Int>` con esas mismas condiciones cuya longitud es un número de 16.384 o menos, como `Array<Int>(256)`, tiene otra optimización en lugar de esta.

La comprobación previa cuesta lo mismo que unas pocas vueltas, así que un bucle que tiene menos comprueba cada celda. También lo hace uno con tanto trabajo aparte para cada celda que nadie notaría la diferencia.

Nadie sabe cuántas vueltas tiene un `while`, ni un `for` con `break` o `return`. Esos comprueban cada celda en las dos primeras, y después el primer y el último índice de las demás, si se cumple todo esto:

- El cuerpo es corto, y no tiene `break` y `continue` a la vez. Las operaciones de los índices también cuentan, así que un cuerpo con dos condiciones sobre varias celdas de una tabla puede ser demasiado largo. Un nombre para un índice que se repite lo acorta.
- Un índice tiene operaciones, como `table[row * width + column]`, o el bucle usa dos celdas distintas o más, con índices como los de arriba, y no las cambia todas, o usa [una fila de una tabla](#rows). Un `while` que solo busca `a[i]` o lo suma a un total comprueba todos los índices, y también uno que intercambia `a[i]` y `a[j]`.
- Un `while` está en una función sin valores de función y sin `try`.

En un `for`, la mejora empieza en las filas de dos o tres celdas. Un `while`, o un `for` con `break` o `return`, necesita filas más largas: con menos de cuatro celdas las comprueba todas. La mejora crece con la longitud. Un bucle que casi siempre tiene cero vueltas, o una sola, tarda más, porque además tiene que averiguar que es corto. Uno que compara dos filas, y encuentra una diferencia en las primeras celdas, puede tardar hasta el doble. Uno que cuenta las celdas que cumplen una condición, de tres en tres celdas de una fila, como las vecinas de una celda, tardó un 35 % más en uno de nuestros equipos y un 5 % más en el otro.

`vela build --optimization-report` muestra estos bucles con el texto `Checked the indexes once`. Uno que además guarda un elemento para la vuelta siguiente, como `a[i - 1]`, puede mostrar en su lugar `Reused elements across iterations`.

### Una tabla hecha con filas {#rows}

Un `Array<Array<Int>>` guarda cada fila en su propio arreglo, así que `table[row][column]` busca primero la fila y después la celda. Cuando la fila es la misma en todas las vueltas, el bucle interior la busca una sola vez:

```vela
fn areas(cells: Array<Array<Int>>, sums: Array<Array<Int>>, count: Int) -> Void {
    for row in 1..count {
        for column in 1..count {
            sums[row][column] = cells[row][column] + sums[row - 1][column] + sums[row][column - 1] - sums[row - 1][column - 1];
        }
    }
}
```

- Las filas tienen números o `Bool`. Las filas de una tabla también pueden ser tablas, como en `cube[z][y][x]`. Con un `List` de filas, la mayoría de los bucles busca la fila en cada vuelta.
- El bucle no pone otra fila en ninguna tabla, y solo llama a funciones que son una sola operación aritmética, como `math.max`. Si llama a un método, a `print`, a una función con un `if` o a una función guardada en una variable, o si tiene un `switch` o un `$"..."`, busca la fila en cada vuelta.
- Una fila que no existe solo falla cuando el programa la usa, en la misma vuelta y con el mismo mensaje de siempre. Un bucle con un `if` que se salta una fila que no existe, como la anterior a la primera, tarda más que sin esta mejora: hasta 1,7 veces con filas de 3 celdas, y 1,2 veces con 40. Usa para esas filas un bucle sin esa parte.
- En un bucle sobre una columna, como `table[row][0]` para cada `row`, el programa comprueba la primera fila y la última antes del bucle, y la celda de cada una en su vuelta.
- Un bucle que se queda con el número menor o mayor, como el de los caminos más cortos entre todos los pares de un grafo, primero [calcula varios elementos a la vez](#choices). Busca las filas una sola vez para las vueltas que quedan.

Un solo arreglo con `row * width + column` sigue ocupando menos memoria, y sus filas están juntas.

## Comparar dos versiones {#compare}

1. Anota las dos revisiones, los comandos, las versiones de Vela y del SDK, el modo de publicación, el sistema operativo, la CPU, los núcleos disponibles, el límite de memoria y el estado de la caché. Usa la misma entrada, semilla, carga de fondo y concurrencia. Comprueba primero los resultados, los fallos y los códigos de salida.
2. Decide qué representa una muestra. Para medir el arranque, lanza un proceso nuevo por muestra. Para medir el trabajo habitual, calienta cada proceso de la misma forma. Separa ambas series. Si una operación breve tarda cero microsegundos, mide un lote e indica su tamaño.
3. Alterna el orden de las ejecuciones, por ejemplo A, B, B, A. Repite con procesos nuevos. Guarda las muestras originales en orden, sus unidades, cuántas descartaste durante el calentamiento y cuántas mediste. Conserva las muestras lentas y registra los fallos por separado.
4. Ordena una copia de cada serie. La **mediana** es el valor central o la media de los dos centrales. Para el **p95**, usa la posición `ceil(0,95 × n)` contando desde 1. Con 100 muestras es la posición 95, índice 94. Indica también el máximo. Con menos de 20 muestras este p95 coincide con el máximo.
5. Presenta A y B juntos. Para el tiempo transcurrido, `100 × (B − A) / A` da el cambio porcentual si A es positivo. Compara el cambio con la variación entre ejecuciones de A. Si la diferencia desaparece al invertir el orden, repite antes de sacar conclusiones.

### Memoria y recolección de basura {#memory}

Anota el pico de memoria residente de cada proceso nuevo. El pico incluye el arranque, el calentamiento y el propio runtime. Indica la mediana y el mayor de esos picos. El pico no permite saber cuántos bytes asignó el programa a lo largo del tiempo ni cuántos objetos siguen vivos.

`vela profile visits.vela --gc` muestra una línea `[gc]` al terminar normalmente. `allocated_bytes`, `gen0`, `gen1`, `gen2` y `pause_ms` abarcan el proceso de la aplicación, incluidos el arranque y el perfilado. El tamaño del montón, la fragmentación y los bytes comprometidos corresponden a la última recolección y pueden valer cero antes de la primera. Para localizar pausas individuales, usa una traza del runtime.

Compara los instantes de las pausas con los lotes lentos. Puede bajar el ritmo de asignación y subir el pico si el programa conserva búferes más grandes. Comprueba ambos con el límite de memoria y la concurrencia que esperas en producción.

## Probar HTTP y SQL con carga {#http}

Mide la latencia en el cliente por ruta y método. Fija el cuerpo de la petición, el tamaño de la respuesta, la autenticación, la reutilización de conexiones, la concurrencia, el calentamiento y la duración. Asigna al generador de carga otros núcleos u otro equipo y comprueba que pueda mantener el ritmo. Repite con varios niveles de concurrencia y separa sus resultados.

Anota las peticiones correctas por segundo, los códigos de estado, los tiempos de espera agotados, la mediana, el p95 y el p99 de latencia, además del tiempo de CPU, el pico de memoria y los datos de GC del servidor. Compara también los cuerpos de las respuestas. Un error rápido puede elevar la tasa de peticiones. Para combinar ejecuciones, usa tiempos individuales o histogramas compatibles; la media de varios p95 no da el p95 de todas las peticiones.

En una ruta que usa [SQL](./data), mide por separado la apertura de la conexión, la consulta con la lectura de las filas y la serialización a JSON. Mantén los mismos datos, índices, límites de las transacciones y [reutilización de conexiones](./data#pooling). Cuenta las consultas y las filas por petición. Si una consulta debe devolver a lo sumo una fila, `db.query_one<T>` devuelve una opción vacía si no hay filas y falla si hay una segunda. `db.query_many<T>` construye la lista completa. Usa parámetros enlazados en ambas versiones.

## Qué miden las pruebas del repositorio {#benchmarks}

Estos comandos usan el código de Vela 0.14.0, Node.js y `vela` instalado. El segundo necesita además `bombardier` en la ruta de búsqueda y el puerto local 18090 libre. Las máscaras del ejemplo asignan los procesadores lógicos 0 y 1 al servidor y del 2 al 7 al cliente. Adáptalas a tu equipo. Fuera de Windows, los scripts usan `taskset` cuando indicas máscaras.

```console
node benchmarks/languages/run.mjs --only vela --tests map,words,graph --rounds 7 --memory yes --json loops.json
node benchmarks/languages/http.mjs --only vela --connections 64 --seconds 5 --server-cores 3 --client-cores fc --json http.json
```

- **Bucles.** Cada proceso muestra el mejor de cinco tiempos. El JSON guarda estas muestras en orden de ejecución, su mínimo, mediana y p95. `--baseline before/main` alterna dos versiones y comprueba sus respuestas. Un `timeSavedPercent` positivo indica menos tiempo, según la media geométrica de los cocientes de medianas de las pruebas. `--memory yes` añade una medición independiente del pico por programa y prueba, en MB decimales en la tabla y bytes en el JSON.
- **HTTP.** `http.mjs` comprueba una respuesta y calienta dos segundos por ruta. Cada intervalo registra las peticiones correctas, la media de peticiones por segundo, la mediana, el p95 y el p99 de latencia en milisegundos. Los errores y las respuestas fuera de 2xx invalidan la ejecución. Las rutas sirven texto, una lista en JSON, un parámetro de la ruta y un JSON de entrada y salida. Ninguna accede a una base de datos.
- **Compilador.** [`vela bench`](../overview/development#metrics) lee los archivos una vez, calienta y alterna 20 compilaciones completas con 20 con caché. Compara el código generado e indica la mediana, el p95 y la media de bytes asignados por pasada en el hilo del compilador. Las pasadas medidas excluyen la lectura del disco y la compilación con el SDK. La aplicación no se ejecuta.

Guarda la referencia con `vela bench visits.vela --output before.json`. Repite con `vela bench visits.vela --compare before.json --regression 10 --output after.json` para que la prueba falle si la mediana de tiempo o los bytes por pasada aumentan más del 10 % en cualquiera de los dos modos.

Usa los [resultados publicados](../overview/performance#repeat) para reproducir una comparación concreta. Para decidir sobre tu aplicación, conserva las mediciones de antes y después con su propia carga.
