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

`--profile-generate` guarda el recuento de llamadas. A partir de 1000 llamadas, `--profile-use` amplía el límite de tamaño para sugerir la expansión de funciones aptas de una sola expresión. El runtime toma la decisión final. Vuelve a generar el perfil si cambian los nombres o la carga. Los perfiles de llamadas y los archivos de referencia de `vela bench` admiten hasta 4 MiB.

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

## Sumar números reales con menos comprobaciones {#real-sums}

Una operación con `Double` o `Float` falla cuando su resultado es infinito o indefinido. En estos dos casos basta una comprobación para varias operaciones, porque el resultado de una suma muestra lo que pasó antes:

| Código | Qué comprueba el programa |
| --- | --- |
| `total + shape.area(scale)` | Solo la suma. El método tiene que ser un único `return` corto con operaciones de números reales, campos y parámetros, el objeto, una variable o un campo, y cada argumento, un valor sin operaciones. Con una interfaz, todas las clases que la implementan necesitan un método así |
| `for x in numbers { total += x; }` | Las variables, una vez, al terminar el bucle, a partir de 12 elementos. El bucle recorre una `List` o un `Array`, y cada instrucción de su cuerpo da un `Double` o `Float` a un `let` o a una variable local declarada antes del bucle |

Si una comprobación falla, el programa repite esas operaciones y comprueba cada una. El fallo tiene el mismo mensaje y la misma línea, y las variables tienen los mismos valores. Por eso, en un bucle con muchos elementos el fallo llega después de leerlos todos.

Un bucle que llama a un método de una interfaz solo tiene la comprobación única de la segunda fila en un programa nativo, el que crea `vela build`. Con `vela run` tiene una comprobación en cada vuelta, porque ahí .NET compila mejor estas llamadas si el bucle se queda en su sitio. Ahí, cada uno de los demás bucles de la segunda fila tarda alrededor de medio milisegundo más la primera vez que tiene 12 elementos, porque .NET lo compila en ese momento.

Estos bucles comprueban cada vuelta:

- Los que tienen un `if`, un `var`, un contador como `count += 1`, un `let` que no es un número real, un `print`, un cambio en un campo o un patrón como `for (precio, unidades) in lineas`. Si necesitas contar y sumar, `numbers.count` o un segundo bucle mantienen rápida la suma.
- Los que llaman a una función o un método de tu programa, salvo que sea un único `return` corto con operaciones. Un `if` en ese `return` conserva las comprobaciones, igual que un método que llama a otro.
- Los que usan `math.sin`, `math.pow` o un redondeo con decimales, como `math.round(x, 2)`. `math.sqrt`, `math.abs`, `math.min`, `math.max` y los redondeos sin decimales no lo impiden.
- Los que tienen una operación en el argumento de una función o un método de tu programa, como `total += item.cost(tasa * 2.0)`, u operaciones con `Int`, como `Double(unidades * 2)`. Escribe `let doble = tasa * 2.0; total += item.cost(doble);` y `Double(unidades) * 2.0`.
- Los que tienen dos o más valores que las variables no muestran, como `1.0 / (x * a) + 1.0 / (x * b)` o `math.min(x * a, 5.0) + math.min(x * b, 6.0)`: un divisor puede ser infinito y su cociente, cero, y un mínimo puede ocultar un operando infinito.
- Los que recorren una fila de una `List<List<Double>>` creada en la misma función.
- Los de un método de un `struct` que usan `self` en su cuerpo, y los de una función que contiene una lambda.

Dividir entre el resultado de un método o compararlo también conserva la comprobación del método, porque pueden ocultar su fallo.

## Marcar posiciones en un arreglo de Bool {#bool-arrays}

Un `Array<Bool>` guardado en un `let` que solo usas por índice o con `length` puede ocupar un bit por elemento en lugar de un byte. La función debe crearlo fuera de sus bucles, y no puede devolverlo, pasarlo a otra función ni contener una lambda. Si la longitud es constante, debe ser de 1024 o más.

En ese arreglo, el compilador sustituye los bucles que solo escriben un valor a distancias regulares, como estos tres:

```vela
for j in (i * i)..=n step i { composite[j] = true; }
for y in 0..height { cells[y * width + x] = alive; }
while j <= n { composite[j] = true; j += i; }
```

El bucle también puede ir hacia atrás, con un paso negativo, un índice como `n - 1 - i` o `j -= i`. El programa comprueba los límites una sola vez y cambia muchos elementos a la vez si la distancia es menor de 64 y el bucle es largo. Los bucles de 16 vueltas o menos se ejecutan como antes. También los que se saldrían del arreglo, que fallan en la misma vuelta. El valor puede ser `true`, `false` o una variable. Otra instrucción en el cuerpo, un valor calculado o un índice como `j * j` impiden esta optimización. Busca `Packed` y `Filled` en la salida de `--optimization-report`.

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
