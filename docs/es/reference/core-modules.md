---
title: "Módulos principales"
description: "Consulta los módulos integrados y sus adaptadores."
---

# Módulos principales

Elige una importación y sigue el enlace a un programa completo. La [galería de paquetes](https://stescobedo92.github.io/vela-packages-io/packages?q=vela.core) muestra las funciones de cada módulo. Los comandos parten de [Vela 0.14.0](../examples/#setup).

| Importación | Ejemplo ejecutable |
| --- | --- |
| `vela.core`, `vela.core.console` | [Leer resultados y códigos de salida](../examples/language-lab#control), y [leer lo que escribe una persona](#console) |
| `vela.core.text`, `vela.core.math`, `vela.core.encoding`, `vela.core.env`, `vela.core.random` | [Transformar texto, leer el entorno y medir tiempo](../examples/files-and-processes#message) |
| `vela.core.crypto`, `vela.core.secret` | [Guardar contraseñas, cifrar valores y ocultar secretos](../guides/secrets-and-encryption) |
| `vela.core.json` | [Escribir y leer registros como JSON](../guides/json) |
| `vela.core.time`, `vela.core.date` | [Trabajar con momentos, zonas horarias y fechas](../guides/date-and-time) |
| `vela.core.io`, `vela.core.system` | [Guardar un informe y capturar la salida de un proceso](../examples/files-and-processes#process) |
| `vela.core.json`, `vela.core.yaml` | [Deserializar registros anidados y colecciones](../examples/data-formats) |
| `vela.core.uuid` | [Recuperar identificadores](../examples/data-formats#streams) |
| `vela.core.bytes`, `vela.core.stream` | [Leer datos binarios](../examples/data-formats#streams) |
| `vela.core.xml`, `vela.core.regex` | [Extraer campos y controlar un patrón inválido](../examples/data-formats#streams) |
| `vela.core.ownership` | [Transferir un recurso y prestarlo en un ámbito limitado](../examples/native-targets#ownership) |
| `vela.core.nuget` | [Llamar a un método estático .NET con una dependencia fijada](../examples/native-targets#managed) |
| `vela.core.tcp` | [Enviar y recibir un eco local](../examples/network-services#tcp) |
| `vela.core.http` | [Probar rutas REST, Swagger, controladores y middleware](../examples/http-pipeline) |
| `vela.core.graphql`, `vela.core.grpc` | [Ejecutar una consulta y llamar a un método tipado](../examples/network-services#rpc) |
| `vela.core.di` | [Comparar servicios singleton, de ámbito, transitorios y con clave](../examples/network-services#di) |
| `vela.core.sqlite` | [Detectar cambios de esquema antes de escribir](../examples/sql-engines#sqlite) |
| `vela.core.duckdb` | [Analizar un lote en memoria](../examples/sql-engines#duckdb) |
| `vela.core.postgres` | [Confirmar, revertir y reintentar una migración](../examples/sql-engines#postgres) |
| `vela.core.app` | [Escribir una aplicación para la web, Android y el escritorio](../guides/apps) |
| `vela.core.gui` | [Componer ventanas, pestañas y eventos de escritorio](../examples/desktop) |
| `vela.core.parallel` | [Ejecutar bucles, sumas y ordenaciones en varios núcleos](../guides/parallel) |
| `vela.core.simd` | [Calcular cuatro números a la vez en imágenes, estadística y simulaciones](../guides/simd) |
| `vela.concurrent` | [Coordinar tareas con un canal, cancelación y un mutex](../examples/concurrent-pipeline) |

El instalador incluye ocho proyectos adaptadores junto al runtime base. Las aplicaciones, GUI, HTTP (incluido GraphQL), gRPC, SQLite, PostgreSQL, DuckDB y YAML se activan mediante importaciones. La inyección de dependencias usa fábricas generadas en el runtime base. Consulta los paquetes de código fuente en la [biblioteca estándar](./standard-library).

## Fallos de los módulos {#failures}

Cada módulo informa de un fallo esperado con una excepción que `catch VelaRuntimeException` recibe, con la línea del programa. La [guía de fallos](../guides/failures) muestra el tipo de cada módulo, las clases de `VelaDatabaseException` y qué ocurre cuando nadie captura un fallo.

## Texto y archivos {#text-and-files}

- `io.write_text`, `io.append_text` e `io.write_lines` escriben UTF-8 sin marca de orden de bytes. `io.read_text` acepta un archivo con la marca o sin ella.
- `json.serialize`, `json.quote`, `json.compact` y `json.pretty` conservan las letras de todos los idiomas. Escapan `<`, `>`, `&`, `'` y `"`, de modo que el texto es seguro dentro de una página HTML. Los emojis también se escapan.
- `print` escribe UTF-8 cuando la salida va a un archivo o a otro programa, también en Windows.
- `io.read_bytes` e `io.write_bytes` leen y escriben un archivo binario.
- `io.write_text_atomic` e `io.write_bytes_atomic` reemplazan un archivo en un solo paso. Otro programa ve el contenido antiguo o el nuevo, nunca una parte, también si el equipo se apaga a la mitad. Después de un fallo, el archivo antiguo sigue ahí. El archivo nuevo toma los permisos de la carpeta en Windows y conserva los del antiguo en Linux y macOS. Windows no puede reemplazar un archivo que otro programa tiene abierto, así que la escritura espera hasta un segundo y después lanza `VelaIoException`.
- `io.list_all_files(folder)` da los archivos de una carpeta y de las carpetas que contiene, en orden. No entra en una carpeta enlazada.
- `io.modified_at(path)` da el [instante](../guides/date-and-time#instants) del último cambio.
- En Linux y macOS solo el usuario actual puede abrir los resultados de `io.temporary_file` e `io.temporary_directory`.

### Un nombre de otra persona {#child}

Nunca unas una carpeta con un nombre que viene de una petición. `io.child(folder, name)` da la ruta solo cuando se queda en la carpeta:

```vela
fn read_upload(folder: Text, name: Text) -> Bytes? {
    let path = io.child(folder, name);
    if !path.has_value || !io.exists(path.value) {
        return none<Bytes>();
    }
    return some<Bytes>(io.read_bytes(path.value));
}
```

No da nada con `..`, una ruta absoluta, una unidad y un enlace que sale de la carpeta. En Windows también rechaza los nombres que Windows lee de otra manera, como `CON`, `a.txt:hidden` y un nombre con un punto al final. El archivo no necesita existir.

La respuesta es correcta cuando la llamas. Si otra persona puede crear enlaces dentro de la carpeta, esa persona todavía puede cambiarla antes de que el programa abra el archivo.

## Leer de la consola {#console}

```vela
let user = console.read_line("User: ");
let password = console.read_password("Password: ");
if user.has_value && password.has_value {
    print($"{user.value} wrote {text.length(password.value)} characters");
}
```

- `console.read_line(prompt)` lee una línea, sin el salto de línea. Al final de la entrada no da nada.
- `console.read_password(prompt)` no muestra lo que la persona escribe. Cuando la entrada viene de un archivo o de otro programa, lee una línea normal.
- `console.read_all()` lee el resto de la entrada.
- La pregunta va a la salida de error, así que no se mezcla con los resultados cuando la salida va a un archivo.
- La entrada es UTF-8 cuando viene de un archivo o de otro programa, también en Windows.

## Salida a un archivo o a otro programa {#output}

En una terminal cada línea aparece al momento. Cuando la salida va a un archivo o a otro programa, como en `app > registro.txt` o `app | sort`, las líneas que llegan juntas comparten una escritura, así que imprimir muchas es varias veces más rápido.

- **A tiempo.** Los primeros 32 textos de cada 10 milisegundos no esperan. Los siguientes salen alrededor de un milisegundo después, también cuando el programa no imprime nada más, así que un servicio puede escribir su registro de este modo.
- **En orden.** Las líneas que esperan salen antes de que el programa escriba en la salida de errores, lea la entrada, inicie otro proceso o llame a una [biblioteca nativa](../guides/native-interop). Un archivo que recibe las dos salidas las tiene en el orden del programa. Si una tubería está llena durante medio segundo, porque su lector está en pausa o es muy lento, un proceso nuevo, una llamada nativa o `read_all` ya no espera a las líneas que imprimió otro hilo. Después de un `await`, una tarea puede continuar en otro hilo.
- **Entera.** Las líneas de varias tareas no se mezclan. Cuando varios programas comparten una tubería en Linux, una línea de hasta 4.096 bytes llega entera, y en macOS una de hasta 512.
- **Completa.** También salen cuando el programa termina: después de `main`, después de un fallo que nadie captura y cuando recibe Ctrl+C, `SIGTERM` o `SIGQUIT`. Un programa no termina mientras el lector de su salida está en pausa, como hace `less`, porque sus líneas se perderían. Una señal espera medio segundo como máximo.
- **Con sus fallos.** Cuando una escritura falla, por ejemplo porque el disco está lleno, un `print`, una pregunta, un proceso o una llamada nativa posterior del hilo que imprimió el texto perdido lanza el fallo. Si no hay ninguno, el programa escribe el fallo en la salida de errores al terminar y su código de salida es 1. Las tareas comparten hilos, así que una puede recibir el fallo del texto perdido de otra. Por eso el programa también avisa de ese fallo al terminar, con código de salida 1, cuando una tarea lo capturó.

Las líneas que esperan se pierden si el proceso termina de golpe:

- algo lo termina a la fuerza, como hacen `kill -9`, el Administrador de tareas de Windows, un corte de luz y `vela run` cuando pulsas Ctrl+C;
- recibe otra señal, como `SIGHUP` cuando se cierra su terminal en Linux y macOS;
- tiene un error grave dentro de una biblioteca nativa;
- agota la pila, por una recursión sin fin que no imprime, en un programa compilado con `vela build`.

Son las líneas del último milisegundo, más o menos, 16.384 caracteres como máximo, y solo cuando el programa estaba imprimiendo muchas. Windows 10 antes de la versión 1803 y Windows Server 2016 o anterior no tienen un temporizador preciso, y ahí una línea puede esperar hasta 16 milisegundos. Hasta la 0.14 cada línea salía antes de la instrucción siguiente.

Un paquete NuGet que usa `Console.Out` sigue las mismas reglas. Uno que abre la salida estándar por su cuenta puede escribir antes que las líneas que esperan.

## Codificaciones {#encoding}

| Función | Resultado |
| --- | --- |
| `encoding.url_encode(text)`, `encoding.url_decode(text)` | Una parte de una URL. `caf%C3%A9%20%26` es `café &`. Un `+` sigue siendo un `+` |
| `encoding.html_encode(text)` | Texto seguro entre las etiquetas de una página y dentro de un atributo con comillas. Las letras de todos los idiomas se conservan |
| `bytes.to_base64(data)`, `bytes.from_base64(text)` | Base64 estándar |
| `bytes.to_base64_url(data)`, `bytes.from_base64_url(text)` | Base64 para una URL, sin relleno |
| `bytes.encode(text)`, `bytes.decode(data)` | Los bytes UTF-8 de un texto, y el texto de los bytes |
| `bytes.concat(left, right)` | Los dos, uno detrás del otro |

Las funciones que leen bytes no dan nada cuando la entrada no es válida. `encoding.url_decode` lanza `VelaFormatException`.

## Funciones de texto {#text}

Todas las comparaciones son ordinales y todos los formatos son iguales en cualquier equipo. Las posiciones y las longitudes cuentan unidades UTF-16. Un argumento incorrecto produce `VelaFormatException`, y una posición fuera del texto produce `VelaIndexOutOfRangeException`.

| Función | Resultado | Notas |
| --- | --- | --- |
| `length(text)` | `Int` | Unidades UTF-16 |
| `code_at(text, index)` | `Int` | La unidad UTF-16 de una posición, de 0 a 65535 |
| `index_of(text, part)`, `last_index_of(text, part)` | `Int?` | Sin valor cuando la parte no aparece |
| `contains`, `starts_with`, `ends_with` | `Bool` | |
| `split(text, separator)` | `List<Text>` | Conserva las partes vacías. El separador no puede estar vacío |
| `lines(text)` | `List<Text>` | Acepta `\n`, `\r\n` y `\r`. El último salto no añade una línea vacía |
| `join(parts, separator)` | `Text` | Crea el texto una sola vez, con su longitud exacta |
| `replace(text, search, replacement)` | `Text` | Reemplaza todas las apariciones |
| `slice(text, start, count)`, `repeat(text, count)` | `Text` | |
| `trim`, `trim_start`, `trim_end` | `Text` | |
| `pad_left(text, width, fill)`, `pad_right(text, width, fill)` | `Text` | `fill` es un carácter, y un espacio cuando falta |
| `format_decimal(value, decimals)`, `format_double(value, decimals)` | `Text` | Siempre un punto y ese número de decimales. Las mitades se alejan de cero |
| `from_int`, `from_decimal` | `Text` | `from_decimal` conserva los ceros finales |
| `try_parse_int`, `try_parse_long`, `try_parse_double`, `try_parse_decimal` | `T?` | |
| `builder()` | `TextBuilder` | Ver más abajo |

Un `TextBuilder` crea un texto largo a partir de muchas partes sin copiar las anteriores. Tiene `append(text)`, `append_int(number)`, `append_char(code)`, `append_line(text)`, `clear()`, `to_text()` y el valor `length`. `append_char` acepta un punto de código Unicode, y también una unidad UTF-16 de `code_at`. `append_line` termina la línea con `\n` en todos los sistemas.

```vela
let output = text.builder();
for index in 1..4 {
    output.append("row ");
    output.append_int(index);
    output.append_line("");
}
print(output.to_text());
```

## Funciones matemáticas {#math}

| Función | Tipo del resultado | Notas |
| --- | --- | --- |
| `round(value, decimals)` | Double, Float, Decimal | Las mitades se alejan de cero: `round(2.5)` es 3. `decimals` es 0 cuando falta |
| `round_even(value, decimals)` | Double, Float, Decimal | Las mitades van al número par: `round_even(2.5)` es 2 |
| `floor`, `ceil`, `truncate` | Double, Float, Decimal | El resultado tiene el tipo del número |
| `sqrt`, `pow`, `exp`, `log`, `log2`, `log10` | Double | `log` es el logaritmo natural |
| `sin`, `cos`, `tan`, `asin`, `acos`, `atan`, `atan2(y, x)` | Double | Ángulos en radianes |
| `pi()` | Double | |

Un resultado que no es un número finito produce `VelaOverflowException`. Un argumento sin resultado real, como `log(0.0)` o `asin(2.0)`, produce `VelaArithmeticException`. Las funciones con resultado `Double` aceptan cualquier número. `round`, `floor`, `ceil` y `truncate` rechazan un número entero, porque la división anterior ya perdió los decimales: escribe `math.round(Double(total) / 3.0)`.

La [guía de texto y números](../guides/text-and-numbers) tiene programas completos.

## HTTP y Swagger {#http-and-swagger-essentials}

```vela
http.use_swagger(server, "Orders API", "v1", "Order operations.");
http.describe(server, "GET", "/health", "Health", "Checks health.", "System", "", "{}", false);
http.describe(server, "GET", "/orders", "Orders", "Lists the orders.", "Orders", "", "[]", false);
http.contract<List<Text>>(server, "GET", "/orders", 200);
http.describe_query<Date>(server, "GET", "/orders", "since", "Orders from this day.", false);
```

`http.with_header(response, name, value)` añade una cabecera a la [respuesta de una ruta](../guides/rest#response-headers). `http.add_header(headers, name, value)` hace lo mismo con las cabeceras de una [petición](../guides/rest#client-safety-defaults).

Swagger sirve `/swagger`, `/swagger/index.html` y `/swagger/v1/swagger.json`. Consulta [OpenAPI y Swagger](/es/guides/swagger).

## Inyección de dependencias {#di-essentials}

```vela
let services = di.create_collection();
di.add_singleton<IClock, SystemClock>(services);
di.add_scoped<RequestContext>(services);
let provider = di.build_provider(services, true);
```

El registro es explícito y genérico. Resuelve con `get_required`, `try_get`, `get_all` y sus variantes con clave. Consulta la [guía de DI](/es/guides/dependency-injection).

## Interfaz gráfica {#gui-essentials}

```vela
let tabs = gui.add_tabs(form, 0, 0, 680, 380);
let page = gui.add_panel(form, "column", 8, 0, 0, 640, 300);
gui.tabs_add(tabs, "Main", page);
```

Los paneles, grupos, pestañas y árboles son identificadores `GuiControl`. Usa `panel_add` para combinarlos. Consulta la [guía de escritorio](/es/guides/gui).
