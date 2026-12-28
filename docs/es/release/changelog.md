---
title: "Historial de cambios"
description: "Resumen de las versiones publicadas de Vela."
---

# Historial de cambios

Consulta también los [cambios de desarrollo](/es/overview/evolucion).

## 0.14.0 {#v0-14-0}

**Sumas de comprobación, grafos y funciones más rápidos.** Compila otra vez tu programa. En la [comparación con otros lenguajes](../overview/performance#from-0-13), calcular un CRC-32 tarda un 72 % menos, llamar a una función que el programa recibe, un 50 % menos, y visitar un grafo, un 29 % menos.

- Un bucle que calcula un CRC con una tabla da ocho pasos a la vez.
- Una suma de números enteros, o de lo que devuelve una función, calcula dos resultados a la vez.
- Una lista de listas que no sale de su función contiene los elementos de las listas interiores, y no una referencia a cada una.
- Un arreglo o una lista de números que cada vuelta de un bucle crea otra vez usa la memoria de la vuelta anterior.
- Multiplicar matrices muy pequeñas, de hasta 7 × 7, tarda alrededor de un 18 % menos que en la 0.13. En la 0.13 tardaba más que en la 0.12.

Consulta la [guía de rendimiento](../guides/performance-tuning) para medir CPU, asignaciones y recolecciones de basura, revisar las decisiones del compilador y comparar versiones. El compilador puede reservar espacio en colecciones, fusionar sumas de enteros y convertir llamadas directas de cola en saltos.

También hay [colecciones compactas y compartidas](../language/collections#storage), [peticiones HTTP con cancelación](../guides/rest#async-client), [caché de respuestas GET públicas](../guides/rest#server-load), [lotes de SQLite](../guides/data#batches) y [vistas diferidas](../guides/apps#rendering).

**Revisa tus programas que envían un cuerpo a una dirección que redirige.** El cliente HTTP ya no envía el cuerpo a otro esquema, host o puerto. Lanza `VelaNetworkException`. Consulta [cómo seguir esa redirección](../guides/rest#client-safety-defaults).

**Corregido:**

- Un bucle que llena un arreglo de `Double` podía dar números incorrectos. Ocurría cuando su cuerpo usaba una variable y después declaraba otra con el mismo nombre, como en `let y = a[i] * k; let k = 8;`.
- Un bucle podía continuar después de un desbordamiento, o terminar con un error de .NET tras una división entre cero. Ocurría cuando su variable tenía el nombre de su propio límite, como en `for n in 0..n`.

## 0.13.0 {#v0-13-0}

**Bucles más rápidos sobre números.** Compila otra vez tu programa. En la [comparación con otros lenguajes](../overview/performance#from-0-12), comparar dos secuencias tarda un 56 % menos, multiplicar dos matrices, un 38 % menos, una imagen del conjunto de Mandelbrot, un 36 % menos, y una suma de divisiones, un 30 % menos.

- Un bucle que suma filas al mismo resultado da cuatro vueltas a la vez.
- Una suma de divisiones o raíces cuadradas las calcula de dos en dos y las suma en el orden de tu código, así que el resultado tiene los mismos dígitos.
- Un bucle que toma el menor o el mayor de varios `Int`, y usa el resultado de la vuelta anterior, calcula cuatro a la vez.
- Un `while` de operaciones `Double` dentro de un `for` avanza dos vueltas del `for` juntas.

Un fallo tiene el mismo mensaje, la misma línea y los mismos valores en los arreglos que antes.

**Corregido:**

- Un programa podía continuar después de un `Int` demasiado grande. Ocurría en un bucle que cambia un arreglo, cuando ningún índice usaba el `let` con ese número, como en `let _k = i + 2147483600;`. Ahora el programa da el fallo de desbordamiento en esa vuelta.
- `vela build` rechazaba un programa válido con el error `CS0128`. Ocurría cuando un elemento cambiaba con el resultado de una función corta y los dos usaban el mismo índice calculado, como en `c[i * w + j] *= price(b, i * w + j)`.
- Un aviso dentro de un bucle, como el de una variable sin usar, hacía más lento ese bucle.

## 0.12.0 {#v0-12-0}

**Bucles más rápidos sobre objetos, grafos y funciones.** Compila otra vez tu programa. En la [comparación con otros lenguajes](../overview/performance#from-0-11), visitar un grafo tarda un 39 % menos, una simulación de objetos, un 32 % menos, y llamar a una función que el programa recibe, un 21 % menos.

- Un bucle que cambia los campos `Double` de los objetos de una lista comprueba juntos los resultados de 64 vueltas. Un fallo tiene el mismo mensaje, la misma línea y los mismos valores en los objetos que antes.
- Un bucle que saca de una lista el número de otra lista, como la visita de un grafo, pide a la memoria las listas siguientes antes de necesitarlas.
- Una suma en un bucle no lleva comprobación cuando su mayor resultado posible cabe en el tipo de la variable.

**Corregido:** `vela build` rechazaba un programa válido que asignaba un campo a sí mismo, como `p.x = p.x`, con el error `CS1717`.

## 0.11.0 {#v0-11-0}

**Listas de registros y textos más rápidos.** Compila otra vez tu programa. En la [comparación con otros lenguajes](../overview/performance#from-0-10), ordenar 500 000 registros tarda un 46 % menos y leer un texto de 200 000 líneas, un 53 % menos.

- Una lista, un array o un mapa contiene los campos de un registro pequeño, y no una referencia a un objeto. Un registro pequeño tiene hasta cuatro campos y 32 bytes.
- `text.split`, `text.lines`, `text.slice` y `text.trim` no copian el texto cuando tu programa solo lee la parte.
- `counts[word] = counts.get_or(word, 0) + 1` y `counts[word] += 1` buscan la clave una sola vez.

**Cuatro números a la vez.** [`vela.core.simd`](../guides/simd) usa las instrucciones vectoriales del procesador en imágenes, estadística y simulaciones.

```vela
let total = simd.of(10.0, 20.0, 30.0, 40.0) * 1.16 + 5.0;
let highest = simd.largest(temperatures);
```

Una imagen de Mandelbrot tarda 3 veces menos con `Double4`, y 21 veces menos si además se reparte entre 8 núcleos. El resultado es el mismo en todos los equipos.

**Revisa tus programas que cambian la misma lista desde varias tareas.** Ya era un error, pero hasta la 0.10 un registro leído de la lista siempre estaba completo. Ahora puede tener campos de dos escrituras. Usa un [`Mutex` o un `Channel`](../language/specification#memory). Un registro en una variable o en un campo de una clase sigue estando completo.

## 0.10.0 {#v0-10-0}

**Usa todos los núcleos.** [`vela.core.parallel`](../guides/parallel) reparte bucles, sumas y ordenaciones entre los núcleos del procesador. En el [programa de prueba](../guides/parallel#speed), cinco pruebas son de 4 a 13 veces más rápidas en un procesador con 24 hilos.

```vela
let income = parallel.sum(sales, fn(sale: Sale) -> Long { return sale.cents; });
```

El compilador rechaza un bucle cuyas iteraciones cambian la misma variable, colección u objeto (`VEL3054`). Antes de la primera iteración, el programa comprueba que los objetos que cambia el bucle son distintos.

**Estructuras dentro de listas.** `points[0].x = 4`, `points[0].x += 1` y `points[0].move(4)` cambian el elemento de una lista o de un array.

**Revisa tus programas que llaman a un método de una estructura guardada en una lista.** Hasta la 0.9.1, `points[0].move(4)` cambiaba una copia sin avisar. Ahora cambia el elemento. Un cambio que solo recibiría una copia, como el de la variable de un `for`, es un error (`VEL3031`).

**Correcciones.** El valor de un campo de una clase puede llamar a una función del programa. Antes, la compilación terminaba con un error de C#.

Los programas de un núcleo tardan lo mismo que con la 0.9.1.

## 0.9.1 {#v0-9-1}

**Ordenaciones y bucles más rápidos.** Compila otra vez tu programa. El lenguaje y las bibliotecas no cambian.

- `sort_with` lee una sola vez los números que compara tu función, y ordena esos números. 500 000 registros tardan un 38 % menos en la [comparación con otros lenguajes](../overview/performance#patch).
- `sort_by` hace lo mismo con números, fechas e instantes.
- Un bucle sobre un arreglo de números enteros que lee el elemento anterior, como `row[j - 1]`, tarda hasta un 41 % menos en la misma comparación.

Si vienes de la 0.8, lee antes los cambios de la 0.9.0.

## 0.9.0 {#v0-9-0}

**Léelo si tienes un servidor HTTP con filtros.** `http.middleware` se ejecuta antes de cada respuesta. En la 0.8 no se ejecutaba para `http.get`, `http.post`, `http.put`, `http.delete`, Swagger, WebSocket ni las direcciones sin ruta, así que un filtro que rechazaba a todos dejaba responder a `/admin`. Un filtro que pide una sesión ahora también la pide en `/swagger`:

```vela
if request.path == "/swagger" || text.starts_with(request.path, "/swagger/") {
    return none<HttpResponse>();
}
```

Vela tiene la licencia **Apache 2.0**.

**Programas más rápidos.** El compilador tiene un optimizador y conserva todas las comprobaciones del lenguaje. En 17 programas que la 0.8.1 también compila, el tiempo es un 58 % menor de media. Las listas de números se ordenan hasta 10 veces más rápido, leer JSON tarda cerca de la mitad y un servidor HTTP responde entre un 9 % y un 35 % más de peticiones por segundo. [Compara Vela con C++, Rust, Go y C#](../overview/performance), también donde es más lento. Los programas nativos ocupan hasta un 25 % más, y `vela build --optimize size` da prioridad al tamaño.

**Fallos que puedes capturar.** Un archivo que no existe, una conexión rechazada y un argumento incorrecto son [excepciones de Vela](../guides/failures). `VelaContractException` se llama ahora `VelaAssertionException`, y un error de base de datos es una `VelaDatabaseException` con las mismas clases en los tres motores. Un fallo que nadie captura escribe una línea y termina con el código 1.

**Una biblioteca más completa.** [Texto, números y redondeo](../guides/text-and-numbers), [fechas, instantes y zonas horarias](../guides/date-and-time), listas con `sort_by`, `map`, `filter` y `sum`, mapas con `get_or`, conjuntos con `union`, archivos binarios, escrituras atómicas y `console.read_line`.

**JSON y bases de datos.** Los registros pueden tener [campos opcionales, enumeraciones, mapas y a sí mismos](../guides/json), y `json.read<T>` dice qué está mal y dónde. Un campo opcional es una [columna que puede ser nula](../guides/data#null) en SQLite, PostgreSQL y DuckDB.

**Seguridad.** La biblioteca incluye [contraseñas, cifrado y secretos](../guides/secrets-and-encryption). Un servidor puede [limitar a cada cliente por ruta, funcionar detrás de un proxy y proteger a los navegadores](../guides/protect-api#limits). `/health/live` y `/health/ready` responden sin token. El cliente HTTP no guarda cookies, porque podía enviar la sesión de un usuario en la petición de otro.

**Lenguaje.** Los métodos pueden ser genéricos, los tipos de función y de tupla pueden ser opcionales, y `Date`, `Instant` y las enumeraciones sin datos tienen orden.

La [lista completa](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/CHANGELOG.md) contiene los demás cambios y correcciones.

## 0.8.1 {#v0-8-1}

**Sustituye la 0.8.0 por esta versión.** El lenguaje y las bibliotecas son los mismos. A los instaladores de la 0.8.0 les faltaban archivos, así que los programas con `vela.core.http`, `vela.core.graphql` o `vela.core.grpc` no compilaban. A los instaladores de Windows también les faltaba un proyecto que necesitan los programas de escritorio y `vela.core.app`. Ahora una versión solo se publica cuando el archivo portátil y el MSI, el PKG o el DEB de cada plataforma compilan un programa con todos los módulos.

## 0.8.0 {#v0-8-0}

**Actualiza si usas paquetes de otras personas.** Una dependencia podía sustituir un módulo del compilador usando su nombre, por ejemplo `vela.core.crypto`. Ahora el compilador usa siempre su propio módulo.

Los tipos y las constantes pertenecen a su módulo. [Dos módulos pueden declarar el mismo nombre](../overview/modulos#type-namespaces) y `alias.Tipo` elige uno. Un nombre ambiguo produce `VEL3050`.

El compilador [reutiliza el código generado de las funciones sin cambios](../overview/development#body-cache) entre comandos en paquetes grandes.

En Linux y macOS la caché de compilación pasa de `/tmp/vela` a `~/.vela/build`, donde otras cuentas no pueden escribir. Borra la carpeta anterior después de actualizar. En un contenedor sin carpeta personal escribible, define `VELA_BUILD_DIR`.

[GraphQL](../guides/graphql) crea ahora un esquema tipado a partir de registros y enumeraciones, con lotes, suscripciones y límites. La ruta solo acepta `POST` como `application/json` y oculta al cliente el mensaje de una excepción.

[gRPC](../guides/grpc) usa ahora mensajes tipados a partir de registros y enumeraciones, con flujos en ambas direcciones, un cliente, autenticación, TLS y comprobación de estado. Vela imprime el contrato `.proto` para otros lenguajes. Una excepción en una función de `grpc.map` llega al cliente sin su mensaje. Los mensajes grandes esperan de uno en uno en un flujo, y el servidor [cierra las conexiones de los clientes que desaparecen](../guides/grpc#security).

En REST, `request.path` tiene ahora la escritura de la ruta registrada. Hasta ahora, un [filtro](../examples/http-pipeline) que la comparaba con `/admin` no detectaba `/ADMIN` ni `/admin/`, y la ruta respondía. Actualiza los servidores que protegen rutas de esta forma.

`registro with { campo: valor }` [copia un registro](../language/tour#copy-a-record) con otros valores. Una variante con datos es una función que puedes pasar por su nombre, y las [listas](../language/collections#list) tienen `copy`, `insert` y `remove_at`.

El nombre de una función es un valor con tipo. Las funciones pueden devolver tuplas, y un parámetro de clase puede tener un nombre reservado por C#.

[`vela.core.app`](../guides/apps) crea una sola aplicación para la web, Android y el escritorio. El sitio web se puede instalar y funciona sin conexión, Android usa controles nativos y las pruebas se ejecutan sin pantalla. `vela new app` crea ahora este tipo de proyecto. La [aplicación portable](../overview/platforms#portable-app) de 0.7.0 se sigue compilando.

[Protege cada ruta de una API](../guides/protect-api) con `@policy` y `@anonymous`, además de `@role`. `http.use_jwt_keys` cambia las claves de firma sin reiniciar, `http.issue_token` entrega tokens y `req.cancellation` detiene el trabajo de un cliente que se fue.

Las compilaciones de prueba de Android conservan su clave de firma, así que una compilación nueva actualiza la aplicación instalada.

`yaml.deserialize_all<T>` lee [textos YAML con varios documentos](../examples/data-formats#yaml-documents). El lector acepta alias, la clave `<<` y las etiquetas estándar, con un límite para lo que añaden los alias. Algunos textos que no son YAML cerraban el programa y ahora no devuelven nada.

Las bibliotecas portables para C y C++ [intercambian registros con los callbacks](../examples/native-targets#callback-records), y varios hilos pueden usar un mismo enlace.

Los programas de escritorio se compilan cuando la caché está detrás de un enlace, como `/tmp` en macOS. `vela run` y `vela build` ya no esperan 15 minutos cuando los inicia `dotnet test`.

Un tipo se puede llamar `Task` o `Action`, y un nombre declarado en un bloque se puede volver a declarar después. Cuando falla una publicación, la CLI muestra el error del SDK de .NET. `NO_COLOR` y `--color never` funcionan también en un servidor de compilación como GitHub Actions.

La [gramática](../language/grammar) está completa y las pruebas la comparan con el compilador. Una [expresión puede seguir en la línea siguiente](../language/grammar#lines) sin paréntesis, y una llamada acepta cualquier argumento de tipo, como `Vector<(Int, Text)>()`. Una lista vacía de parámetros genéricos, `<>`, es ahora un error.

Un error de sintaxis da un solo mensaje, en el lugar donde falta algo. Un programa con más de 500 niveles anidados informa de `P019`. Antes detenía el compilador.

El [modelo de memoria](../language/specification#memory) define cómo pueden compartir datos las tareas. La [guía de concurrencia](../guides/concurrency#share-data) tiene un ejemplo completo.

Las listas son más rápidas. Una vacía ocupa 32 bytes en lugar de 56.

### Registro de paquetes {#package-registry}

- `vela-registry` es ahora un servidor de galería completo, con cuentas, verificación en dos pasos, claves de API con permisos y caducidad, propietarios, prefijos reservados, búsqueda, descargas, versiones ocultas y obsoletas. Firma los destinos TUF en la misma transacción que publica y los renueva antes de que caduquen. La clave raíz permanece sin conexión.
- `vela-registry export-static` escribe una fuente firmada de solo lectura para alojamientos estáticos. También hay una imagen de contenedor sin privilegios y con sistema de archivos de solo lectura.
- `vela package trust` fija un registro por la huella de su raíz, `vela package source` establece tu registro predeterminado y `vela package restore` restaura un proyecto completo con las versiones de `vela.lock`.
- `add` y `restore` incluyen las dependencias de los paquetes, eligen una versión de cada uno y explican los conflictos. Si `add` o `update` fallan, `vela.toml` no cambia.
- `pack` incluye el readme, el icono y los datos de la galería y comprueba el archivo con las reglas del registro.
- `vela.lock` anota el SHA-256 de cada archivo del registro, y las restauraciones y compilaciones rechazan otro distinto para una versión bloqueada. Los bloqueos anteriores siguen siendo válidos. `vela package restore --locked` falla en lugar de modificar el bloqueo, que es lo que conviene [en CI](/es/guides/publish-packages#ci).
- El servidor tiene [límites por cuenta](/es/registry-security#quotas) y para todo el registro, y comandos para [quitar un paquete malicioso](/es/registry-security#removal) o cerrar una cuenta. Publicar en un registro grande ya no retrasa las demás escrituras.
- Cambiar o restablecer una contraseña borra las claves de API de la cuenta. Las contraseñas incorrectas se cuentan por cuenta y red. Al quitar a un propietario se retiran las invitaciones que envió. Una cuenta no puede ocupar todos los puestos de carga y se rechazan los archivos con un directorio ZIP ambiguo.

Al actualizar, ten en cuenta que ya no hay un registro predeterminado. Usa `--source`, `VELA_REGISTRY_SOURCE` o `vela package source`. El servidor tiene otra configuración y otras rutas, y `vela-registry import` publica los archivos existentes. Los nombres publicados usan minúsculas. Necesitar dos versiones incompatibles de un paquete es ahora un error.

Consulta [Publicar y consumir paquetes](/es/guides/publish-packages) y [Ejecutar un registro propio](/es/guides/run-registry).

## 0.7.0

Crea aplicaciones de escritorio, WebAssembly y Android con `vela new app`. Las plantillas experimentales `kernel` y `realtime` generan proyectos para Multiboot y controladores de tiempo acotado. Consulta los [destinos, herramientas y límites](../overview/platforms).

La [guía de la versión](../overview/next) cubre YAML tipado, contratos de bases de datos, préstamos de recursos, compatibilidad ABI y Native AOT. Un modo AOT explícito exige una compilación nativa. Se corrige la recuperación de la caché de ejecución y se actualiza YamlDotNet a 18.1.2.

## 0.6.0

[Ejecuta los ejemplos](../overview/release-06) de SQL verificado, migraciones por lote atómico, streams asíncronos, perfiles, bloqueo NuGet y destinos LLVM, C/C++, WebAssembly y WASI. La [API de tareas](../overview/tareas) muestra HTTP, inyección de dependencias, SQLite y Swagger. Revisa los [límites de migración y despliegue](../overview/evolucion) antes de actualizar.

## 0.5.0

- `OrderedMap`, `MultiMap`, `LruCache`, `Trie` y `UnionFind`.
- Swagger y OpenAPI en `vela.core.http`, activados en la plantilla de API.
- `vela.core.di` con inyección por constructor, ciclos de vida, ámbitos, claves, validación y liberación.
- Paneles, grupos, pestañas, árbol, diálogos, portapapeles, temporizadores, ejecución en el hilo de interfaz y estilos.
- Análisis `vela vet`, consola interactiva `vela repl` y descubrimiento de archivos `*_test.vela` fuera de paquetes mediante `vela test`.
- Ampliación de las guías y ejemplos ejecutables.

## 0.4.0

- Confianza explícita, rotación de raíces, protección frente a retrocesos y reverificación de caché. Las restauraciones sin firma requieren `--allow-unsigned`.
- Publicación autenticada, limitada e inmutable por HTTPS.
- Correcciones de nulos en arreglos, igualdad de opcionales, estructuras y resultados, enlaces `catch`, conversiones JSON, bases cerradas y gestión de recursos.
- Validación de entradas y límites de tramas LSP. Corrección de cadenas y JSON en GraphQL.
- Unificación de intervalos de versiones en registros HTTP y de archivos.

## 0.3.1

- Propiedad de recursos en ABI v2, identificadores de tareas, importaciones de texto y decimales, cabeceras C11.
- SQLite, PostgreSQL, funciones con capturas, restauración de paquetes, publicación en galería y fundamentos del servidor de lenguaje.

## 0.3.0

- Avalonia con diseños, menús, más controles y eventos tipados.
- REST, GraphQL y gRPC con sus módulos de núcleo.
- Distribución de adaptadores HTTP y gRPC. Documentación con Mintlify.

## 0.2.0
Primer soporte de interfaces gráficas de escritorio.

## 0.1.0
Primera versión pública del compilador.

Consulta el [historial completo](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/CHANGELOG.md).
