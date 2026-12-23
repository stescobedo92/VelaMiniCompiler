---
title: "Vela 0.6.0 del código al despliegue"
description: "Reproduce las pruebas de SQL, compilación incremental, NuGet, LLVM, C, C++, navegador, WASI y ejecución de Vela 0.6.0."
lang: es-MX
---

# Vela 0.6.0 del código al despliegue

Usa la [distribución 0.6.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.6.0) con los [ejemplos de la misma versión](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.6.0/examples/integration). El instalador y el archivo completo incluyen los adaptadores. Empieza en la raíz del repositorio con el SDK de .NET 10 instalado. El primer comando debe imprimir `vela 0.6.0`.

~~~powershell
vela --version
cd examples/integration
vela test checked-sql.vela
vela test analytics.vela
vela test standard-data.vela
vela run config.vela
vela vet resources.vela --deny-warnings
vela run resources.vela
~~~

Las pruebas usan datos desechables. La [API de tareas](./tareas) tiene su propio directorio de trabajo y su propia base de datos. Los primeros cuatro programas ejecutan tres archivos de pruebas locales y un lector de configuración. El ejemplo de recursos termina sin advertencias.

## Contratos SQL y migraciones {#sql}

El siguiente servicio de incidencias declara dos tablas, las crea en memoria y enlaza parámetros según el orden de los campos del registro. Los resultados se asignan por nombre de columna, incluidos los alias. Cambia `g.id = $1` por `g.name = $1` en la consulta paginada y ejecuta `vela check checked-sql.vela`. Debes obtener `VEL3047` porque el parámetro es entero y `name` es texto. Restaura la comparación antes de repetir la prueba.

<<< @/_archive/v0.6.0/checked-sql.vela

| Operación | Contrato |
| --- | --- |
| `create_table<T>` | Crea la tabla indicada por `@table` si falta. Solo admite campos escalares públicos. Conserva intactas las tablas existentes. |
| `query_checked<T>` | Proyección literal, alias, uniones internas por igualdad, comparaciones unidas por `AND`, `COUNT(*)`, `GROUP BY`, `ORDER BY` y parámetros opcionales para `LIMIT` y `OFFSET`. Puedes omitir el registro de parámetros si la consulta no los usa. |
| `execute_checked` | Un `INSERT` literal con columnas explícitas y valores posicionales, o un `UPDATE` o `DELETE` con filtro obligatorio. |
| `select_range`, `select_join`, `group_count` | Límites inclusivos `min_` y `max_`, campos `left_` y `right_` y recuento de tipo `Long`. |
| `query_checked_async` y `execute_checked_async` | Los mismos contratos con un último argumento de cancelación. El proveedor determina qué operaciones ejecuta de forma asíncrona. |

El compilador compara el SQL con el esquema declarado sin abrir conexiones. Si alguien renombra una columna de producción, la diferencia se detecta al ejecutar contra esa base. Respeta las mayúsculas de cada motor y entrecomilla los nombres que mezclan mayúsculas y minúsculas. Para SQL específico del proveedor usa `query_many` o `execute_typed` con valores enlazados. Evita concatenar datos de peticiones en el SQL.

SQLite, PostgreSQL y DuckDB comparten el mecanismo de historial. Ordena los archivos por nombre, por ejemplo `001.sql` y `001.down.sql`. Una transacción abarca el lote pendiente y su historial. `revert` revierte el mayor nombre aplicado. Deja el control de transacciones fuera de los scripts. SQLite usa una transacción de escritura, PostgreSQL adquiere un bloqueo consultivo durante la transacción y DuckDB coordina los escritores del proceso. La prueba de SQLite revierte un lote fallido y repite el arranque desde cuatro conexiones. [Ejecuta PostgreSQL por separado](./support#transactions).

## Datos binarios y configuración {#data}

`stream.read_async` devuelve hasta 16 MiB por llamada. Una lectura puede ser parcial y cero bytes indican el final. El producto escalar vectorizado amplía los productos antes de sumarlos en un `Long`. Las dos secuencias deben tener igual longitud.

<<< @/../examples/integration/standard-data.vela

`yaml.get` lee mapas planos. `yaml.get_path` admite mapas anidados e índices de secuencia desde cero separados por puntos. La búsqueda acepta hasta 32 niveles y un documento de 1.048.576 caracteres como máximo. Rechaza claves repetidas, etiquetas explícitas y anclas. Un valor ausente o inválido devuelve `None`.

<<< @/_archive/v0.6.0/config.vela

En Windows x64 con las [herramientas nativas](/es/guides/targets), ejecuta `vela publish config.vela --target win-x64 --mode native-aot --output target/config` y después `./target/config/config.exe`. El ejecutable imprime `Vela`. YAML se suma a [HTTP y SQLite](./development#aot) en este modo. GUI, gRPC, PostgreSQL, DuckDB y paquetes NuGet administrados siguen usando el framework al solicitar AOT.

## Dependencias y perfil de ejecución {#build}

~~~powershell
vela watch ../packages/vela-cli-app
~~~

Guarda un archivo de código en un paquete local referenciado. La salida muestra cuántas carpetas se vigilan y cuántos cuerpos de función se reutilizan. El compilador sigue la cadena de llamadas y conserva código independiente aunque un archivo anterior cambie de tamaño. Los cambios de tipos compartidos, importaciones y constantes pueden requerir una pasada completa. La caché dura una sesión. Desde la versión 0.8.0, [cada cuerpo se sigue por separado y se guarda entre comandos](./development#body-cache). Cada proyecto generado tiene su propia carpeta de salida del SDK para evitar que compilaciones paralelas escriban archivos intermedios en el runtime instalado. El depurador, el perfilador, la cobertura y el índice semántico recorren los cuerpos que analizan. Detén la vigilancia con Ctrl+C.

`vela bench ../packages/tasks-api` alterna 20 pasadas completas y con caché, y compara el código generado. `--check` exige reducir un 25 % la memoria asignada en el hilo del compilador para la carga elegida. CI usa 513 funciones. La medición excluye la lectura de disco y la compilación del SDK. `vela profile portable-control.vela` muestra en la salida de error el recuento de llamadas y el tiempo por función, incluidas las llamadas anidadas y las esperas. Si sumas esos tiempos, contarás varias veces el trabajo anidado.

## Compilaciones reproducibles con NuGet {#lock}

~~~powershell
vela nuget-lock managed
vela test managed
vela nuget-lock managed --target win-x64
vela publish managed --target win-x64 --mode framework-dependent
~~~

Ejecuta el primer y el tercer comando al aprobar cambios en el grafo. Guarda en el repositorio `vela.nuget.lock.json` y un `vela.nuget.<rid>.lock.json` por destino. El SDK comprueba versiones y huellas de contenido de paquetes directos y transitivos. Desde la versión 0.9.0, el primer `run`, `test` o `build` de un destino crea el bloqueo que falta y lo indica. Con `--locked`, adecuado para CI, el comando falla en su lugar. Un bloqueo que existe se aplica siempre: una versión desactualizada genera `NU1004`. Revisa los cambios antes de regenerar el bloqueo. El archivo independiente `vela.lock` corresponde a paquetes de Vela.

## LLVM, C y C++ {#portable}

Instala Clang y el enlazador del destino. El analizador portable resuelve declaraciones y ámbitos en expresiones con tipos (HIR). La siguiente fase genera bloques con saltos explícitos y valores de asignación única (MIR). La reducción de constantes conserva las comprobaciones de desbordamiento. El emisor LLVM comprueba divisiones y desplazamientos antes de ejecutarlos. La ruta habitual de .NET mantiene su propio análisis y generación.

<<< @/_archive/v0.6.0/portable-control.vela

~~~powershell
$source = 'portable-control.vela'
vela run $source
vela portable $source --target llvm --output target/ir
vela portable $source --target object --output target/obj
vela portable $source --target native --output target/bin
vela build $source --target wasm32 --output target/web
vela build $source --target wasi --output target/wasi
node ../../eng/tests/portable-control.mjs target/web/portable-control.wasm target/wasi/portable-control.wasm
~~~

La ABI pasa `Int`, `UInt`, `Long`, `Float`, `Double` y `Bool` por valor. La cabecera generada incluye una función para recibir un registro plano. Expande sus campos en orden de declaración y el llamador conserva la propiedad de los datos. No se intercambian punteros ni asignadores de memoria. En Windows usa una consola de desarrollador de Visual Studio. En Linux sustituye `.obj` por `.o` y quita el sufijo del ejecutable.

<<< @/_archive/v0.6.0/portable-control.c

~~~powershell
clang -std=c17 -Itarget/obj portable-control.c target/obj/portable-control.obj -o target/check.exe
./target/check.exe
clang++ -std=c++17 -x c++ -Itarget/obj portable-control.c -x none target/obj/portable-control.obj -o target/check-cpp.exe
./target/check-cpp.exe
~~~

Se admiten argumentos escalares, parámetros de registros planos, variables locales, asignaciones, llamadas, `if`, `while`, `break`, `continue` y aserciones. Los adaptadores administrados y las colecciones dinámicas quedan fuera. La entrada nativa o WASI requiere `fn main() -> Int`. El desbordamiento de enteros, los desplazamientos inválidos, el divisor cero y los resultados flotantes no finitos de operaciones aritméticas interrumpen la ejecución.

## Navegador y WASI {#wasm}

Sirve `target/web` por HTTP local y ejecuta lo siguiente en la consola de esa página. Debes ver una lista vacía de importaciones, `11` y `6000000000n`. JavaScript representa `i64` mediante `BigInt`.

~~~js
const bytes = await (await fetch('./portable-control.wasm')).arrayBuffer()
const { module, instance } = await WebAssembly.instantiate(bytes)
console.log(WebAssembly.Module.imports(module))
console.log(instance.exports.vela_subtotal(5))
console.log(instance.exports.vela_twice(3000000000n))
~~~

La [prueba de Node](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.6.0/eng/tests/portable-control.mjs) verifica 1.000 entradas y siete operaciones que deben fallar. El comando WASI Preview 1 solo importa `proc_exit` y termina con código cero. `vela portable` selecciona esta ruta explícitamente. Los alias para archivos individuales del ejemplo también la seleccionan sin un modo explícito y con `VELA_WASM_EXPERIMENTAL` sin definir. La carga experimental de .NET sigue una ruta distinta. Los resultados se limitan al subconjunto sin asignación dinámica.

## Propiedad de streams {#resources}

<<< @/../examples/integration/resources.vela

Inserta `io.rewind(file)` después de `read_then_release(file)` y ejecuta `vela vet resources.vela --deny-warnings`. El analizador sigue la llamada diferida a `release` e informa `VET1004`. `VET1005` detecta que se devuelve un stream cuyo cierre ya está programado. `VET1006` avisa de un cierre posible en una rama o un bucle. Se cubren alias inmutables y llamadas posicionales directas con funciones de cierre identificables. Queda pendiente demostrar tiempos de vida en todas las capturas, tareas concurrentes y punteros externos.

## Verificación de la versión {#verify}

Ejecuta desde la raíz con el historial de versiones disponible.

~~~powershell
dotnet build Vela.slnx -c Release
dotnet test Vela.slnx -c Release --no-build
pwsh ./eng/tests/development.ps1
pwsh ./eng/tests/release-06.ps1
pwsh ./eng/tests/compatibility.ps1
~~~

La comprobación compara 36 ejemplos de la versión 0.4.0 y 40 de la 0.5.0. Cada versión incluye un ejemplo inválido a propósito que debe seguir produciendo `VEL3004`. La prueba verifica los diagnósticos del código fuente. Consulta la [evolución](./evolucion) y las [pruebas para producción](./produccion) para conocer el alcance pendiente.
