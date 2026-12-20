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

Espera cinco pruebas de los proyectos, ocho pruebas de desarrollo, una medición de compilación, una ejecución con métricas y un módulo LLVM. La primera compilación restaura paquetes NuGet. La [prueba de PostgreSQL](./support#transactions) usa una conexión independiente. Las comprobaciones nativas y de WebAssembly también requieren Clang.

## Visibilidad, editor y compilación incremental {#projects}

Un miembro privado solo es accesible desde el tipo que lo declara. Uno interno queda dentro del paquete. Los campos y métodos públicos son accesibles a través del tipo visible. Los campos privados conservan argumentos posicionales en el constructor. Mantén públicos los campos de contratos JSON o SQL. El siguiente programa calcula 12 mediante un método público. Cambiar `item.total()` por `item.price()` produce `VEL3043`.

<<< @/../examples/integration/record-methods.vela

Abre `examples/packages/stock` con `vela-lsp --stdio`. Desde la llamada a `stock.reserve`, ve a la definición, busca referencias y revisa los cambios de un renombrado. El editor usa los textos abiertos antes que el contenido del disco. Revisa los cambios antes de aplicarlos. El análisis del proyecto resuelve símbolos del paquete. Las dependencias externas requieren revisión separada.

El modo de vigilancia conserva sintaxis sin cambios y ciertas funciones con un solo retorno. Invalida las funciones que las llaman de forma transitiva por identificador. Los cambios en importaciones, tipos y dependencias ambiguas pueden exigir más trabajo. Si cambia la posición del archivo se vuelve a analizar. El depurador, la cobertura y la indexación semántica recorren el cuerpo completo.

## Controladores y políticas HTTP {#web}

La prueba escucha en un puerto aleatorio de la interfaz local. El filtro síncrono devuelve 403 para el elemento cero y el asíncrono rechaza el elemento uno. Las demás solicitudes llegan al controlador. La comprobación de disponibilidad devuelve 204. El punto de entrada `main` es independiente. Configura `VELA_JWT_SECRET` con un secreto aleatorio de al menos 32 bytes en UTF-8. Sin el secreto se detiene el inicio.

<<< @/../examples/integration/web-pipeline.vela

Para `GET /private/profile` en el puerto 8093, un token ausente o inválido produce 401. Un usuario autenticado sin el rol `admin` recibe 403. Un token HS256 válido con emisor `vela-demo`, audiencia `admin-api`, caducidad y `role` igual a `admin` recibe 200. Usa un emisor de confianza. JWT protege todo el servidor configurado, incluidas las rutas de salud y documentación. Separa los servidores si necesitan políticas distintas.

Configura `http.use_tls(server, pfxPath, password)` antes de iniciar. Usa HTTPS fuera de las pruebas locales. CORS admite un origen exacto. Los límites usan ventanas fijas por IP remota y devuelven 429. `http.middleware` y `http.middleware_async` se ejecutan en orden de registro en las rutas tipadas. La primera respuesta detiene la cadena. WebSockets procesa mensajes de texto UTF-8 con tamaño limitado. Las [pruebas de transporte](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Http.Runtime.Tests/PipelineTests.cs) cubren TLS, autorización, orígenes, límites y tramas fragmentadas.

## JSON anidado y SQL tipado {#data}

Ejecuta `dotnet $vela test typed-data.vela` desde `examples/integration`. Puedes anidar listas y registros no genéricos. El texto requerido se valida también dentro de cada elemento. La deserialización devuelve `None` ante datos inválidos. El compilador rechaza tipos recursivos y campos privados. El generador limita la profundidad a 32 y visita hasta 2.048 nodos del esquema. Los campos `Option` quedan fuera del contrato.

<<< @/../examples/integration/typed-data.vela

Los parámetros se enlazan en orden de declaración con `$1`, `$2` y los siguientes. El compilador comprueba los campos. Las pruebas de SQLite y PostgreSQL envían `Uuid`, `Date` y `Bytes` como parámetros y los recuperan sin convertir el resultado a JSON. El proveedor valida el SQL y el lector comprueba nombres y valores al ejecutar. Usa alias idénticos a los campos del registro. `query_one` rechaza una segunda fila. `query_many` materializa el resultado completo, así que limita el tamaño en SQL. `select_where` genera la proyección y condiciones de igualdad unidas por `AND` a partir de una tabla literal y un filtro. Para uniones o rangos usa SQL parametrizado.

Asocia cada migración a su inversa. `migrate` omite `*.down.sql`. En SQLite y PostgreSQL, `revert` elige el mayor nombre de archivo aplicado en orden ordinal y ejecuta la inversa y el borrado del historial en una transacción. Usa nombres con ceros a la izquierda, un solo proceso de migración y una copia de seguridad probada. El ejemplo elimina una tabla de una base temporal.

<<< @/../examples/integration/migrations/001_catalog.sql

<<< @/../examples/integration/migrations/001_catalog.down.sql

DuckDB admite consultas tipadas locales y transacciones. El ejemplo lee un mapa YAML plano, revierte una venta y confirma otra. El lector rechaza alias, etiquetas, claves duplicadas y colecciones anidadas. Acepta un único documento de hasta 1.048.576 caracteres.

<<< @/../examples/integration/analytics.vela

## Fechas, identificadores y entrada acotada {#language}

`Date` representa un día del calendario sin zona horaria. `Uuid` admite el formato con guiones. `Bytes` ofrece vistas inmutables, conversión UTF-8 estricta y JSON en Base64. Cada lectura del stream devuelve hasta 16 MiB y puede ser parcial. Un bloque vacío indica el final. `simd.sum_bytes` usa instrucciones vectoriales cuando están disponibles y procesa el resto de forma escalar. Las expresiones regulares se ejecutan sin retroceso con un límite de 250 ms. El lector XML desactiva las DTD.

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

La auditoría de la solución incluye las dependencias del compilador. Las aplicaciones generadas con enlaces NuGet también tratan los avisos de auditoría como errores. Audita la aplicación desplegada y sus fuentes antes de publicar. `vela.lock` no fija el grafo transitivo completo de NuGet. Siguen disponibles los parámetros de texto, los manejadores HTTP directos y la compilación administrada.

## Medición y perfil de ejecución {#metrics}

~~~powershell
dotnet $vela bench examples/packages/tasks-api
dotnet $vela profile examples/integration/arithmetic.vela
~~~

`bench` lee los archivos una vez, prepara ambas rutas y mide 20 muestras alternadas por ruta. Compara el código generado en cada pasada. Informa la mediana, el percentil 95 y la media de bytes asignados en el hilo del compilador. Excluye el SDK, la restauración y la lectura del disco. `profile` ejecuta el programa con sus argumentos y conserva su código de salida. Separa compilación, construcción con el SDK y tiempo de ejecución. El tiempo de CPU y el pico de memoria dependen del sistema operativo. Registra SDK, equipo y estado de la caché al comparar resultados.

## Native AOT con HTTP y SQLite {#aot}

En Windows x64 con los [requisitos de Native AOT](/es/guides/targets), ejecuta el binario desde la carpeta de integración para que encuentre sus migraciones. Imprime `typed data OK`. Distribuye toda la salida, incluida la biblioteca nativa de SQLite, y proporciona las migraciones por separado. GUI, gRPC, PostgreSQL, DuckDB, YAML y las referencias NuGet externas siguen seleccionando el modo dependiente del framework ante una solicitud de AOT.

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

El comando experimental `portable` acepta un archivo. Tras las comprobaciones del código fuente se generan expresiones tipadas (HIR), instrucciones de asignación única (MIR), reducción de constantes e IR de LLVM. El backend administrado mantiene su propia emisión. Esta gramática describe el núcleo soportado. Las listas de parámetros y argumentos pueden estar vacías. Los nombres de función usan identificadores ASCII.

~~~text
module     = function, { function } ;
function   = [visibility], "fn", name, "(", [parameters], ")", "->", "Int", "{", {binding}, "return", expr, ";", "}" ;
visibility = "public" | "private" | "internal" ;
parameters = name, ":", "Int", { ",", name, ":", "Int" } ;
binding    = "let", name, [":", "Int"], "=", expr, ";" ;
expr       = product, { ("+" | "-"), product } ;
product    = atom, { "*", atom } ;
atom       = integer | name | name, "(", [expr, {",", expr}], ")" | "(", expr, ")" ;
~~~

Los valores son enteros con signo de 32 bits. Los operadores con la misma precedencia se asocian a la izquierda. Los argumentos se evalúan en orden. Cada variable local se inicializa una vez. Los desbordamientos interrumpen la ejecución, incluidas las expresiones constantes fuera de rango. Solo se exportan las funciones públicas y `main` con el prefijo `vela_`. Un ejecutable nativo requiere `main` sin parámetros. La sintaxis no soportada interrumpe la compilación.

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

El subconjunto portable copia enteros por valor. Las vistas de `Bytes` comparten memoria inmutable. Un stream mantiene un cursor mutable y dos nombres pueden apuntar al mismo cursor. Cerrar cualquiera invalida ambos. `vela vet --deny-warnings` informa `VET1004` en la última llamada del ejemplo. Sustituye el cierre explícito por `defer stream.close(file)` para conservar el recurso hasta salir del bloque.

~~~vela
include vela.core.stream as stream;
fn main() -> Void {
    let file = stream.memory();
    let alias = file;
    stream.close(alias);
    stream.rewind(file);
}
~~~

El análisis sigue alias inmutables dentro de un bloque lineal. Una garantía de propiedad al estilo de Rust requeriría un grafo de flujo de control, reglas de movimiento y préstamo, inferencia de tiempos de vida, comprobaciones en cada unión y límites explícitos para FFI y tareas asíncronas. Mientras esas reglas no cubran todas las rutas, conserva la liberación explícita y trata el diagnóstico como advertencia.
