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

## HTTP y Swagger {#http-and-swagger-essentials}

```vela
http.use_swagger(server, "Orders API", "v1", "Order operations.");
http.describe(server, "GET", "/health", "Health", "Checks health.", "System", "", "{}", false);
```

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
