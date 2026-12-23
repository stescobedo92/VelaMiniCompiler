---
title: "Módulos principales"
description: "Consulta los módulos integrados y sus adaptadores."
---

# Módulos principales

Elige una importación y sigue el enlace a un programa completo. La [galería de paquetes](https://stescobedo92.github.io/vela-packages-io/packages?q=vela.core) muestra las funciones de cada módulo. Los comandos parten de [Vela 0.8.0](../examples/#setup).

| Importación | Ejemplo ejecutable |
| --- | --- |
| `vela.core`, `vela.core.console` | [Leer resultados y códigos de salida](../examples/language-lab#control) |
| `vela.core.text`, `vela.core.math`, `vela.core.encoding`, `vela.core.env`, `vela.core.time`, `vela.core.random` | [Transformar texto, leer el entorno y medir tiempo](../examples/files-and-processes#message) |
| `vela.core.crypto` | [Verificar un mensaje con HMAC](../examples/files-and-processes#message) |
| `vela.core.io`, `vela.core.system` | [Guardar un informe y capturar la salida de un proceso](../examples/files-and-processes#process) |
| `vela.core.json`, `vela.core.yaml` | [Deserializar registros anidados y colecciones](../examples/data-formats) |
| `vela.core.date`, `vela.core.uuid` | [Validar años bisiestos y recuperar identificadores](../examples/data-formats#streams) |
| `vela.core.bytes`, `vela.core.stream`, `vela.core.simd` | [Leer datos binarios y calcular un producto escalar](../examples/data-formats#streams) |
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
| `vela.concurrent` | [Coordinar tareas con un canal, cancelación y un mutex](../examples/concurrent-pipeline) |

El instalador incluye ocho proyectos adaptadores junto al runtime base. Las aplicaciones, GUI, HTTP (incluido GraphQL), gRPC, SQLite, PostgreSQL, DuckDB y YAML se activan mediante importaciones. La inyección de dependencias usa fábricas generadas en el runtime base. Consulta los paquetes de código fuente en la [biblioteca estándar](./standard-library).

## Fallos de los módulos {#failures}

Cada módulo informa de un fallo esperado con una excepción que `catch VelaRuntimeException` recibe, con la línea del programa. La [guía de fallos](../guides/failures) muestra el tipo de cada módulo, las clases de `VelaDatabaseException` y qué ocurre cuando nadie captura un fallo.

## Texto y archivos {#text-and-files}

- `io.write_text`, `io.append_text` e `io.write_lines` escriben UTF-8 sin marca de orden de bytes. `io.read_text` acepta un archivo con la marca o sin ella.
- `json.serialize`, `json.quote`, `json.compact` y `json.pretty` conservan las letras de todos los idiomas. Escapan `<`, `>`, `&`, `'` y `"`, de modo que el texto es seguro dentro de una página HTML. Los emojis también se escapan.
- `print` escribe UTF-8 cuando la salida va a un archivo o a otro programa, también en Windows.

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
