---
title: "Ejemplos de desarrollo"
description: "Ejecuta y revisa los ejemplos de web, datos, herramientas, interoperabilidad y compilación portable en master."
---

# Ejemplos de desarrollo

Usa la [CLI de desarrollo](./modulos#preparar-la-cli) del mismo repositorio que los ejemplos. La [hoja de ruta](./evolucion) distingue las rutas probadas de los criterios de publicación pendientes. Los comandos parten de la raíz del repositorio salvo cuando un paso cambia de carpeta.

~~~powershell
dotnet build Vela.slnx -c Release
$vela = (Resolve-Path src/Vela.Cli/bin/Release/net10.0/vela.dll).Path
dotnet $vela doctor
dotnet $vela workspace test examples/packages
pwsh -NoProfile -File eng/tests/development.ps1
~~~

Espera cinco pruebas de los proyectos, las pruebas de integración, una medición de compilación, una ejecución con métricas y un módulo LLVM. La primera compilación restaura paquetes NuGet. La [prueba de PostgreSQL](./support#transactions) usa una conexión independiente. Las comprobaciones nativas y de WebAssembly también requieren Clang.

## Visibilidad, editor y compilación incremental {#projects}

Un miembro privado solo es accesible desde el tipo que lo declara. Uno interno queda dentro del paquete. Los campos y métodos públicos son accesibles a través del tipo visible. Los campos privados conservan argumentos posicionales en el constructor. Mantén públicos los campos de contratos JSON o SQL. El siguiente programa calcula 12 mediante un método público. Cambiar `item.total()` por `item.price()` produce `VEL3043`.

<<< @/../examples/integration/record-methods.vela

Abre `examples/packages/stock` con `vela-lsp --stdio`. Desde la llamada a `stock.reserve`, ve a la definición, busca referencias y revisa los cambios de un renombrado. El editor usa los textos abiertos antes que el contenido del disco. Revisa los cambios antes de aplicarlos. El análisis del proyecto resuelve símbolos del paquete. Las dependencias externas requieren revisión separada.

La vigilancia incluye carpetas de dependencias externas e invalida la cadena de llamadas. [Mide la reutilización y el tiempo por función](./release-06#build).

## Reutilizar cuerpos de función sin cambios {#body-cache}

::: info Desde Vela 0.8.0
Esta sección necesita Vela 0.8.0 o posterior. La versión 0.7.0 solo reutiliza cuerpos mientras `vela watch` está en marcha.
:::

El compilador conserva el código generado de cada función y método. Un cuerpo se vuelve a generar cuando cambia su texto, su posición, las importaciones de su archivo o la interfaz de algo que nombra. La interfaz es una firma, un tipo con sus campos, un enum o una constante. Por eso, cambiar el cuerpo de una función no afecta a quienes la llaman, y cambiar un registro solo afecta al código que puede llegar a él.

| Cambio | Se genera de nuevo |
| --- | --- |
| El cuerpo de `price` | `price`, y lo que esté debajo en el archivo si cambia el número de líneas |
| La firma de `price` | `price` y las funciones que la nombran |
| Un campo de `Item` | Las funciones y métodos que nombran `Item`, directamente o a través de otra firma o tipo |
| Un `include` de un archivo | Todos los cuerpos de ese archivo |

Los paquetes con al menos 128 K caracteres de código, dependencias incluidas, guardan además este resultado en la [caché de compilación](../reference/cli). El siguiente `check`, `run`, `build` o `test` parte de ahí. El siguiente script crea un paquete con 6000 funciones y lo comprueba dos veces. La segunda debería tardar menos, y `bench` indica 6001 cuerpos reutilizados.

~~~powershell
$app = New-Item -ItemType Directory large/src -Force
@"
[package]
name = "demo.large"
version = "0.1.0"
kind = "application"
"@ | Set-Content large/vela.toml
$text = foreach ($i in 1..6000) { "fn item$i(n: Int) -> Int { let m = n + $i; return m * 2; }" }
$text | Set-Content $app/items.vela
"fn main() -> Int { print(item6000(1)); return 0; }" | Set-Content $app/main.vela

(Measure-Command { dotnet $vela check large }).TotalMilliseconds
(Measure-Command { dotnet $vela check large }).TotalMilliseconds
dotnet $vela bench large
~~~

En un paquete con 10 001 funciones y 1,3 MB de código, `vela check` tardaba 729 ms antes de este cambio. Ahora tarda 481 ms con la caché vacía y 255 ms con la caché guardada. Son medianas del compilador Native AOT en un equipo Windows x64. Por debajo del límite, leer el archivo cuesta tanto como lo que ahorra.

`vela clean` borra el código guardado. Un archivo dañado o escrito por otra compilación de Vela se ignora. Los cuerpos que serializan JSON o YAML o comprueban SQL con un esquema se generan siempre, porque también modifican otras partes del programa. La cobertura, el perfil, el depurador, `vela ir` y los programas que importan `vela.core.stream` o `vela.core.ownership` recorren todos los cuerpos.

## Controladores y políticas HTTP {#web}

La prueba escucha en un puerto aleatorio de la interfaz local. El filtro síncrono devuelve 403 para el elemento cero y el asíncrono rechaza el elemento uno. Las demás solicitudes llegan al controlador. La comprobación de disponibilidad devuelve 204. El punto de entrada `main` es independiente. Configura `VELA_JWT_SECRET` con un secreto aleatorio de al menos 32 bytes en UTF-8. Sin el secreto se detiene el inicio.

<<< @/../examples/integration/web-pipeline.vela

Para `GET /private/profile` en el puerto 8093, un token ausente o inválido produce 401. Un usuario autenticado sin el rol `admin` recibe 403. Un token HS256 válido con emisor `vela-demo`, audiencia `admin-api`, caducidad y `role` igual a `admin` recibe 200. Usa un emisor de confianza. JWT protege todo el servidor configurado, también la documentación. Las rutas de salud responden sin token. Separa los servidores si necesitan políticas distintas. Desde la versión 0.8.0, [cada ruta puede tener su propia política](../guides/protect-api) o responder sin token.

Configura `http.use_tls(server, pfxPath, password)` antes de iniciar. Usa HTTPS fuera de las pruebas locales. CORS admite un origen exacto. Los [límites](../guides/protect-api#limits) usan ventanas fijas por cliente y devuelven 429. `http.middleware` y `http.middleware_async` se ejecutan en orden de registro en las rutas tipadas y antes de cada petición GraphQL. La primera respuesta detiene la cadena. WebSockets procesa mensajes de texto UTF-8 con tamaño limitado. Las [pruebas de transporte](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Http.Runtime.Tests/PipelineTests.cs) cubren TLS, autorización, orígenes, límites y tramas fragmentadas.

## JSON anidado y SQL tipado {#data}

Ejecuta `dotnet $vela test typed-data.vela` desde `examples/integration`. Puedes anidar listas y registros no genéricos. El texto requerido se valida también dentro de cada elemento. La deserialización devuelve `None` ante datos inválidos. El compilador rechaza tipos recursivos y campos privados. El generador limita la profundidad a 32 y visita hasta 2.048 nodos del esquema. Los campos `Option` quedan fuera del contrato.

<<< @/../examples/integration/typed-data.vela

Los parámetros se enlazan en orden de declaración con `$1`, `$2` y los siguientes. El compilador comprueba los campos. Las pruebas de SQLite y PostgreSQL envían `Uuid`, `Date` y `Bytes` como parámetros y los recuperan sin convertir el resultado a JSON. El proveedor valida el SQL y el lector comprueba nombres y valores al ejecutar. Usa alias idénticos a los campos del registro. `query_one` rechaza una segunda fila. `query_many` materializa el resultado completo, así que limita el tamaño en SQL. `select_where` genera la proyección y condiciones de igualdad unidas por `AND` a partir de una tabla literal y un filtro. Usa [consultas verificadas, uniones y rangos](./release-06#sql) para comprobar el esquema declarado.

Asocia cada migración a su inversa. `migrate` omite `*.down.sql`. En SQLite, PostgreSQL y DuckDB, `revert` elige el mayor nombre de archivo aplicado en orden ordinal y ejecuta la inversa y el borrado del historial en una transacción. Usa nombres con ceros a la izquierda, un solo proceso de migración y una copia de seguridad probada. El ejemplo elimina una tabla de una base temporal.

<<< @/../examples/integration/migrations/001_catalog.sql

<<< @/../examples/integration/migrations/001_catalog.down.sql

DuckDB admite consultas tipadas locales y transacciones. El ejemplo lee un mapa YAML plano, revierte una venta y confirma otra. El lector de mapas planos rechaza claves duplicadas y colecciones anidadas. Acepta un único documento de hasta 1.048.576 caracteres. Mira [qué alias y etiquetas acepta](./next#yaml).

<<< @/../examples/integration/analytics.vela

## Fechas, identificadores y entrada acotada {#language}

`Date` representa un día del calendario sin zona horaria, e [`Instant`](../guides/date-and-time) un momento exacto. `Uuid` admite el formato con guiones. `Bytes` ofrece vistas inmutables, conversión UTF-8 estricta y JSON en Base64. Cada lectura del stream devuelve hasta 16 MiB y puede ser parcial. Un bloque vacío indica el final. `simd.sum_bytes` usa instrucciones vectoriales cuando están disponibles y procesa el resto de forma escalar. Las expresiones regulares se ejecutan sin retroceso con un límite de 250 ms. El lector XML desactiva las DTD.

<<< @/../examples/integration/standard-data.vela

## Paquetes administrados y compatibilidad {#nuget}

La aplicación raíz habilita referencias NuGet con versiones exactas `x.y.z`. Usa paquetes y fuentes de confianza. La restauración incorpora dependencias ejecutables. El SDK comprueba la firma estática durante `build`, `test` o `run`. `check` comprueba el paquete declarado y los tipos escalares de Vela. El ejemplo debe imprimir `tasks`.

<<< @/../examples/integration/managed/vela.toml

<<< @/../examples/integration/managed/src/main.vela

~~~powershell
dotnet $vela run examples/integration/managed
dotnet list Vela.slnx package --vulnerable --include-transitive
dotnet test Vela.slnx -c Release --no-build
~~~

La auditoría de la solución incluye las dependencias del compilador. Las aplicaciones generadas con enlaces NuGet también tratan los avisos de auditoría como errores. Audita la aplicación desplegada y sus fuentes antes de publicar. `vela.lock` registra los paquetes de Vela. [Fija el grafo de NuGet por separado](./release-06#lock). Siguen disponibles los parámetros de texto, los manejadores HTTP directos y la compilación administrada.

## Medición y perfil de ejecución {#metrics}

~~~powershell
dotnet $vela bench examples/packages/tasks-api
dotnet $vela profile examples/integration/arithmetic.vela
~~~

`bench` lee los archivos una vez, prepara ambas rutas y mide 20 muestras alternadas por ruta. Compara el código generado en cada pasada. Informa la mediana, el percentil 95 y la media de bytes asignados en el hilo del compilador. Excluye el SDK, la restauración y la lectura del disco. `profile` ejecuta el programa con sus argumentos y conserva su código de salida. Separa compilación, construcción con el SDK y tiempo de ejecución. El tiempo de CPU y el pico de memoria dependen del sistema operativo. Registra SDK, equipo y estado de la caché al comparar resultados.

## Native AOT con HTTP y SQLite {#aot}

En Windows x64 con los [requisitos de Native AOT](/es/guides/targets), ejecuta el binario desde la carpeta de integración para que encuentre sus migraciones. Imprime `typed data OK`. Distribuye toda la salida, incluida la biblioteca nativa de SQLite, y proporciona las migraciones por separado. En la copia en desarrollo, una solicitud explícita de AOT genera código nativo o devuelve un error. Comprueba la [matriz de adaptadores](./next#adapters).

~~~powershell
Push-Location examples/integration
dotnet $vela publish typed-data.vela --target win-x64 --output target/sqlite
& ./target/sqlite/typed-data.exe
Pop-Location
~~~

HTTP conserva el modo dependiente del framework por defecto. Pasa `--mode native-aot` para publicar la API de tareas como aplicación nativa. El primer comando ejecuta una copia temporal en un puerto local aleatorio. Comprueba el esquema de arreglo en OpenAPI, inserta una tarea y la lee desde el endpoint tipado con una base temporal. Los comandos siguientes compilan tu copia. Ejecútala en la carpeta de la aplicación con `migrations` disponible y el puerto 8081 libre.

~~~powershell
pwsh -NoProfile -File eng/tests/native-http.ps1
Push-Location examples/packages/tasks-api
dotnet $vela publish . --target win-x64 --mode native-aot --output target/native-http
& ./target/native-http/main.exe
Pop-Location
~~~

Abre [Swagger UI](http://127.0.0.1:8081/swagger) y sigue el [tutorial de la API](./tareas). Detén el proceso con `Ctrl+C`. La publicación incluye una biblioteca nativa de SQLite. Compara la carpeta de despliegue completa para evaluar los [tamaños de distribución](./produccion#evidencia-de-esta-revision). Verifica las extensiones HTTP y los certificados en tu destino.

## Subconjunto portable de enteros {#portable}

Este ejemplo inicial usa enteros de 32 bits con signo. El [ejemplo portable completo](./release-06#portable) añade registros, bucles, aritmética comprobada y seis tipos escalares. Las funciones públicas y `main` se exportan con el prefijo `vela_`.

<<< @/../examples/integration/arithmetic.vela

Usa Clang y el enlazador del destino en el PATH o asigna la ruta del compilador a `VELA_CLANG`. WebAssembly requiere `wasm-ld` y esta prueba usa Node.js. En una terminal de desarrollo x64 de Visual Studio con herramientas LLVM ejecuta los siguientes comandos.

~~~powershell
$src = 'examples/integration/arithmetic.vela'
$out = 'target/portable/check'
dotnet $vela portable $src --target llvm --output $out
dotnet $vela portable $src --target native --output $out
& "./$out/arithmetic.exe"
dotnet $vela portable $src --target object --output $out
clang++ -std=c++17 "-I$out" examples/integration/arithmetic.cpp "$out/arithmetic.obj" -o "$out/caller.exe"
& "./$out/caller.exe"
dotnet $vela portable $src --target wasm32 --output $out
node eng/tests/portable.mjs "$out/arithmetic.wasm"
~~~

La cabecera de C usa `int32_t` y enlace C. El consumidor C++ imprime 37. En Linux usa `.o` para el objeto y `.out` para el ejecutable. La prueba de WebAssembly compara 1.000 llamadas con aritmética de JavaScript y comprueba dos desbordamientos. El módulo no requiere sistema de archivos ni importaciones WASI. Estas pruebas cubren únicamente la ABI de enteros.

<<< @/../examples/integration/arithmetic.cpp

## Evaluación de propiedad de memoria {#ownership}

El subconjunto portable copia escalares por valor. Las vistas de `Bytes` comparten memoria inmutable. Un stream mantiene un cursor mutable y dos nombres pueden apuntar al mismo cursor. Cerrar cualquiera invalida ambos. `vela vet --deny-warnings` informa `VET1004` en la última llamada del ejemplo. Sustituye el cierre explícito por `defer stream.close(file)` para conservar el recurso hasta salir del bloque.

~~~vela
include vela.core.stream as stream;
fn main() -> Void {
    let file = stream.memory();
    let alias = file;
    stream.close(alias);
    stream.rewind(file);
}
~~~

Consulta los [tiempos de vida de streams](./release-06#resources) para conocer los diagnósticos de ramas, bucles y funciones de cierre y sus límites.
