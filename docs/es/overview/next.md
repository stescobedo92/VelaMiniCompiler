---
title: "Vela 0.7.0 en la práctica"
description: "Prueba el compilador local con bases de datos reales, una biblioteca nativa, YAML tipado y el navegador."
lang: es-MX
---

# Vela 0.7.0 en la práctica

Consulta los [destinos de aplicaciones y firmware](/es/overview/platforms) para probar escritorio, navegador, Android, Multiboot y ATmega2560 con la CLI local.

Instala [Vela 0.7.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.7.0) o compila el [código de la etiqueta v0.7.0](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.7.0). Consulta las [reglas del lenguaje](../language/specification), la [versión anterior](./release-06) y los [límites conocidos](./evolucion).

## Ejecutar esta copia del repositorio {#build}

Empieza en la raíz del repositorio con el SDK de .NET 10 y PowerShell 7. Esta función selecciona el compilador nuevo solo en la terminal actual.

~~~powershell
dotnet build Vela.slnx -c Release
$compiler = (Resolve-Path src/Vela.Cli/bin/Release/net10.0/vela.dll).Path
function Invoke-VelaLocal { & dotnet $compiler @args }
dotnet test Vela.slnx -c Release --no-build
./eng/tests/development.ps1
./eng/tests/compatibility.ps1
~~~

El primer script ejecuta los ejemplos de desarrollo, incluidos los casos de error. El segundo usa el historial de Git para comprobar el código fuente de 116 ejemplos de las versiones 0.4, 0.5 y 0.6. Necesita una copia con esos tres commits disponibles. Las secciones siguientes explican cómo repetir las pruebas individuales. Las compilaciones nativas necesitan el compilador y el enlazador de la plataforma.

## 0.8 · Detectar cambios de esquema antes de escribir {#data}

El compilador coteja los literales SQL con `@table`. En ejecución, cada sentencia comprobada consulta únicamente las tablas que utiliza, incluidos ambos lados de una unión. El adaptador usa la misma conexión y la transacción activa, también en llamadas asíncronas. Compara nombres, tipos de almacenamiento normalizados y restricciones de nulabilidad. El orden puede variar. Una columna adicional, ausente o de otro tipo provoca un error antes de enviar la sentencia, incluso si la consulta devolvería cero filas.

~~~powershell
Invoke-VelaLocal test examples/integration/checked-sql.vela
Push-Location examples/integration
try { Invoke-VelaLocal test analytics.vela } finally { Pop-Location }
~~~

Usa `db.matches_table<T>(conn)` para consultar el estado sin escribir. `create_table<T>` también valida tablas preexistentes. `execute_checked`, `query_checked`, sus formas asíncronas y los constructores con esquema aplican la comprobación. El SQL libre y `execute_typed` la omiten. Cada sentencia requiere lecturas del catálogo. Si hay DDL concurrente, coordina el despliegue y usa una transacción explícita. Quedan fuera los índices, valores predeterminados, claves foráneas y datos existentes.

<<< @/../examples/integration/checked-sql.vela

### Recuperar una operación en otro servidor PostgreSQL {#recovery}

Usa `migrate_once(cadena, directorio, idOperacion)` o `revert_once`. Cada operación toma una copia de los scripts y registra su identificador y una huella que incluye el contenido y la dirección junto con el historial en la misma transacción. Una repetición devuelve el resultado booleano guardado. Reutilizar el identificador con otra entrada falla. Asigna otro identificador a cada despliegue y conserva los comprobantes y scripts originales mientras haya reintentos posibles.

El adaptador realiza hasta tres intentos ante fallos transitorios. Configura una lista de servidores PostgreSQL para la conmutación. La base debe garantizar un único primario de escritura, replicación duradera y una ruta de esquemas estable. Evita controlar transacciones o producir efectos externos desde los scripts. El mecanismo no recupera comprobantes perdidos por la replicación ni reconcilia dos primarios activos. Las escrituras de la aplicación nunca se repiten automáticamente.

~~~powershell
./eng/tests/postgres-recovery.ps1 -PgBin 'C:\Program Files\PostgreSQL\17\bin'
~~~

La prueba crea dos servidores temporales con contraseña en la interfaz local. Espera la reproducción del registro WAL, detiene el primer servidor, promueve la réplica y repite la operación. Después solicita dos reversiones con el mismo identificador y comprueba que una repetición tardía no reinstala el lote. Ejecuta el ejemplo solo en bases desechables.

<<< @/../examples/integration/postgres-recovery.vela

## 0.9 · Inspeccionar las representaciones intermedias {#ir}

~~~powershell
Invoke-VelaLocal ir examples/integration/loans.vela --target hir
Invoke-VelaLocal ir examples/integration/loans.vela --target mir
~~~

HIR identifica las instrucciones y los bloques del código fuente. MIR agrupa operaciones en regiones y describe cada valor por su código de operación, operandos, posición, conversión y tipo. C# y LLVM portable consumen el mismo plan de control, operaciones de expresión y destinos de llamada. El generador de C# aún participa en la resolución de tipos. El perfil portable comprueba que pueda representar cada operación y genera sus propias instrucciones de máquina. El formato de inspección puede cambiar.

Prueba `ir examples/integration/portable-control.vela --target mir`. Busca `mixed`, la multiplicación `as Double : Double` y `Select`. La conversión de `-8` a `Double` preserva el signo. La operación `extend` convierte el máximo `UInt` en `4294967295L`. Las pruebas comparan ambos resultados en los destinos portables.

## 1.0 y 1.1 · Comprobar una actualización nativa {#ffi}

~~~powershell
./eng/tests/native-abi.ps1
Invoke-VelaLocal portable examples/integration/portable-control.vela --target shared --output target/control
Invoke-VelaLocal publish examples/packages/vela-math --output target/math
Invoke-VelaLocal abi-check target/math/vela_math.velaabi.json target/math/vela_math.velaabi.json
~~~

En Windows usa una terminal de desarrollo x64 con Clang y `lib.exe`. En Linux usa Clang. El script compila los clientes una vez contra el ejemplo 0.1.0, añade una exportación, genera 0.2.0 y vuelve a ejecutar los mismos binarios. Cada cliente comprueba 10.000 resultados de texto. `abi-check` recibe primero el manifiesto base y luego el candidato. Comparar un archivo consigo mismo sirve para verificar la instalación. Comprueba huella, identidad, plataforma, nombre de biblioteca, versión del protocolo, símbolos existentes y firmas ordenadas. Permite exportaciones nuevas. Un código de salida distinto de cero indica que no se debe aprobar la actualización. Los cambios de comportamiento requieren pruebas de cliente.

El importador generado libera resultados de texto, arreglos y opciones mediante `vela_buffer_release` de la biblioteca productora. En C usa `vela_buffer_drop(&value)` para limpiar también el descriptor original. Nunca liberes una copia que apunte a la misma memoria.

<<< @/../examples/integration/abi-owner.c

El encabezado portable declara los hijos antes que sus contenedores. `VelaCall_restock` devuelve un `Vela_Order` por valor. Por debajo, la función escribe cada hoja en un puntero de salida. Para una llamada aislada, el callback solo vive durante la invocación. Para reutilizarlo, guarda un `VelaBinding_invoice` en una dirección estable. Inicialízalo con `VelaEmpty_invoice`, registra el contexto con `VelaBind_invoice`, llama a `VelaInvoke_invoice` y termina con `VelaRelease_invoice` antes de descargar la biblioteca.

El cliente conserva la estructura. No copies un enlace activo ni dejes que una excepción atraviese C. Una liberación durante una llamada devuelve falso. En la versión 0.7.0 el cliente también debe serializar las llamadas, y una llamada dentro de otra devuelve falso. La prueba de C y C++ invoca 10.000 veces y comprueba que se libera el contexto una sola vez. Esta interfaz portable es independiente del protocolo con estado y búfer de `public ffi fn`. Se validaron clientes en Windows x64 y Linux x64. La matriz de CI también ejecuta el guion en macOS.

::: info Después de Vela 0.7.0
Un callback puede recibir y devolver registros, también anidados. El encabezado los entrega al cliente como estructuras de C. Varios hilos pueden usar un enlace a la vez, un callback puede volver a llamarlo, y `VelaRelease_invoice` devuelve falso hasta que terminan todas las llamadas. Este recuento cuesta 7 ns por llamada: 10 ns en lugar de 3 ns en una prueba con un hilo. Mira [registros e hilos en un ejemplo](../examples/native-targets#callback-records).
:::

<<< @/../examples/integration/portable-control.vela

<<< @/../examples/integration/portable-control.c

## 1.2 · Leer YAML tipado {#yaml}

~~~powershell
Invoke-VelaLocal run examples/integration/config.vela
~~~

`yaml.deserialize<T>(texto)` devuelve `Option<T>`. El compilador genera lectores para registros públicos acíclicos, registros genéricos concretos, listas, arreglos de tamaño fijo, `HashMap<Text, T>`, campos opcionales y escalares. Un opcional ausente o nulo produce `None`. Una clave extra o duplicada, un campo obligatorio ausente o un valor inválido rechaza el documento completo. Pon entre comillas el texto que parezca un número o booleano. El lector usa números decimales al estilo JSON, flotantes finitos y las formas habituales de booleanos y nulos. Acepta hasta 1.048.576 unidades UTF-16 y profundidad 32, y rechaza las claves complejas.

::: info Después de Vela 0.7.0
`yaml.deserialize_all<T>(texto)` devuelve `Option<List<T>>` con un valor por documento. El lector acepta alias, la clave de combinación `<<` y las etiquetas `!!str`, `!!int`, `!!float`, `!!bool`, `!!null`, `!!map` y `!!seq`. Cualquier otra etiqueta rechaza el texto, y ninguna crea un tipo del programa. Los alias pueden añadir hasta 1.048.576 nodos y caracteres a un texto, así que un archivo pequeño no puede llenar la memoria. Un alias no puede contenerse a sí mismo. Mira el [ejemplo con varios documentos](../examples/data-formats#yaml-documents).
:::

<<< @/../examples/integration/config.vela

## 1.3 · Aplicaciones para navegador y nativas {#targets}

~~~powershell
Invoke-VelaLocal publish examples/integration/config.vela --target browser-wasm --output target/web
node target/web/vela-main.js
Invoke-VelaLocal publish examples/integration/loans.vela --target browser-wasm --mode native-aot --output target/web-aot
Invoke-VelaLocal publish examples/language-foundations.vela --target browser-wasm --mode native-aot --output target/web-async
node target/web-async/vela-main.js
Invoke-VelaLocal publish examples/api-grpc.vela --mode native-aot --output target/rpc
Invoke-VelaLocal publish examples/integration/postgres-recovery.vela --mode native-aot --output target/recovery
~~~

Sirve el directorio completo por HTTP y abre `index.html`. El ejemplo `loans` imprime `Vela`. El cargador comprueba la integridad de los archivos comprimidos `.bin` y los descomprime mediante `DecompressionStream`. Conserva los nombres y sirve los módulos JavaScript con su tipo MIME. Node 24 también ejecuta el lanzador. El AOT del navegador requiere `wasm-tools` para el SDK seleccionado. El compilador comprueba que el SDK enlazó bitcode LLVM.

En Windows x64, `loans` AOT pasó de 10,50 MiB a unos 2,43 MiB de sitio publicado al optimizar el enlace y distribuir una sola copia comprimida de los módulos. La cifra varía según el SDK y el programa. No mide la memoria durante la ejecución. El navegador admite paquetes NuGet compatibles con su entorno. Los adaptadores de escritorio, servidores, bases de datos y bibliotecas nativas necesitan otro destino.

Elige una carpeta de salida exclusiva para el sitio. Al volver a publicar, Vela conserva los archivos ajenos y comprueba las huellas de los que generó. Si modificaste un archivo que necesita reemplazar, detiene la publicación. Elimina solo los archivos obsoletos de `_framework` registrados en la caché local que siguen intactos.

El sitio `target/web-async` ejecuta una clase a través de una interfaz asíncrona. Debes ver `42`, `finally` y `deferred cleanup`, en ese orden. Comprueba la misma salida en el navegador y en Node.

<<< @/../examples/language-foundations.vela

En Windows x64, `target/rpc/api-grpc.exe` inicia un servicio HTTP/2 local y realiza una llamada. Usa `-NativeApp ./target/recovery/postgres-recovery.exe` con el script de PostgreSQL anterior. Valida cada destino por separado.

Con `wasm-tools`, Clang y Node 24, ejecuta `./eng/tests/browser-aot.ps1` para comprobar el presupuesto de 3 MiB del ejemplo `loans`, rechazar un módulo alterado y validar el LLVM de la aplicación.

### Adaptadores y dependencias {#adapters}

El modo explícito `--mode native-aot` debe producir código nativo o fallar. El modo automático puede elegir el runtime compartido. El guion valida DuckDB y la interfaz sin ventana. Para comprobar la interfaz visualmente, ejecuta el binario sin `VELA_UI_HEADLESS`. La cuadrícula de texto muestra una columna de solo lectura. DuckDB requiere distribuir la biblioteca nativa junto al ejecutable. La prueba lee 4.105 filas y valida también UUID, fecha, decimales, booleanos y bytes.

~~~powershell
./eng/tests/native-adapters.ps1
$package = "examples/integration/managed"
Invoke-VelaLocal nuget-lock $package --target win-x64 --mode native-aot
Invoke-VelaLocal publish $package --target win-x64 --mode native-aot --output target/native-package
Invoke-VelaLocal nuget-lock $package --target browser-wasm
Invoke-VelaLocal publish $package --target browser-wasm --output target/web-package
node target/web-package/vela-main.js
~~~

En Linux x64 usa `linux-x64` en ambas órdenes nativas. Se comprobó el mismo resultado que en Windows x64. El ejemplo de Humanizer debe imprimir `tasks`. Genera el bloqueo con el mismo destino, modo y SDK que usarás para publicar. Verifica el grafo de dependencias antes de aceptar un bloqueo nuevo. Las dependencias que necesitan generación dinámica de código pueden fallar durante AOT.

Con el SDK 10.0.403 se probaron las dos variantes en Chrome y Node.js. El sitio de Humanizer ocupó 2,95 MiB en modo administrado y 3,13 MiB con AOT. Para probar este último, añade `--mode native-aot` al bloqueo y a la publicación para `browser-wasm`. La reducción de tamaño depende del contenido de cada aplicación.

<<< @/../examples/integration/analytics.vela

## 2.0 · LLVM, propiedad y préstamos {#loans}

~~~powershell
Invoke-VelaLocal run examples/integration/loans.vela
Invoke-VelaLocal run examples/integration/ownership.vela
Invoke-VelaLocal ir examples/language-foundations.vela --target bitcode --output target/bitcode
Invoke-VelaLocal ir examples/language-foundations.vela --target llvm --output target/ir
Invoke-VelaLocal portable examples/integration/portable-control.vela --target llvm
Invoke-VelaLocal portable examples/integration/portable-control.vela --target wasm32
~~~

Una función activa las comprobaciones de streams al llamar a `move`, `borrow` o `borrow_mut`. Mover invalida el nombre anterior. Varios préstamos compartidos pueden observar la longitud. Leer desplaza el cursor y exige acceso exclusivo. El préstamo termina al salir del bloque. Sustituir `write_label(writer)` por `write_label(owner)` debe generar `VEL3048`. El análisis rechaza capturas, préstamos que escapan y rutas conflictivas de forma conservadora. El análisis sigue los préstamos a través de funciones síncronas con parámetros `ByteStream`, incluso con recursión. Cambia `borrow_mut(owner)` por `borrow(owner)` y verás que la escritura dentro de `write_label` falla en compilación. No establece las garantías de Rust sobre tipos y funciones arbitrarios.

<<< @/../examples/integration/loans.vela

`vela.core.ownership` exige una instancia o colección nueva. `borrow` permite leer campos o elementos escalares, `borrow_mut` permite cambiarlos y `move` invalida el nombre anterior. A diferencia de los préstamos de stream, los de agregados terminan tras el último uso en su región. Mueve `receive(editor, 3)` después de `mem.move(stock)` para provocar `VEL3049`. El diagnóstico también bloquea escrituras mediante un préstamo compartido, capturas y escapes en funciones analizadas. Es un perfil explícito. Los objetos administrados ordinarios conservan su semántica de referencias.

<<< @/../examples/integration/ownership.vela

`ir --target bitcode` conserva el módulo de aplicación que genera la ruta AOT de WebAssembly. `ir --target llvm` usa Clang para mostrarlo como texto. Requieren `wasm-tools`. El ejemplo usa interfaces, clases, funciones asíncronas y limpieza. El módulo necesita el runtime y el resto del enlace de WebAssembly. Para un binario sin ese runtime, `portable --target llvm` admite operaciones escalares, bucles, selección, llamadas, registros anidados de entrada y salida y callbacks. Un paso cero o un callback nulo invocado provoca una trampa.
