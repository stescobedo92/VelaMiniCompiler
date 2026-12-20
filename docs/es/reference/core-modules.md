---
title: "Módulos principales"
description: "Consulta los módulos integrados y sus adaptadores."
---

# Módulos principales

Para el compilador de la rama `master`, consulta los [ejemplos de desarrollo y sus límites](/es/overview/development#language).

| Módulo | Función |
| --- | --- |
| `vela.core` | Operaciones básicas del lenguaje y runtime predeterminado |
| `vela.core.console` | Salida estándar, errores y color |
| `vela.core.io`, `env` y `system` | Archivos, entorno y ejecución limitada de procesos |
| `vela.core.json`, `text`, `encoding` y `crypto` | Conversión de datos, hash, comparación en tiempo constante y valores hexadecimales aleatorios |
| `vela.core.math`, `time` y `random` | Cálculo, reloj y números aleatorios |
| `vela.core.tcp` | TCP sin cifrado con límites |
| `vela.core.gui` | Formularios Avalonia, controles, contenedores, pestañas, árboles, diálogos, portapapeles, temporizadores y envío al hilo de interfaz |
| `vela.core.http` | Servidor REST Kestrel, cliente TLS con lectura completa o por bloques, Swagger UI y OpenAPI |
| `vela.core.graphql` | Esquemas GraphQL en el servidor HTTP |
| `vela.core.grpc` | Clientes y servidores gRPC de llamadas unarias |
| `vela.core.di` | Colección y proveedor de servicios, inyección por constructor, ámbitos y claves |
| `vela.core.sqlite` y `postgres` | Bases de datos, parámetros y migraciones de directorio |
| `vela.concurrent` | Cancelación, mutex, bloqueos de lectura y escritura, `sleep_async`, grupos de tareas y canales tipados `Channel<T>` |

Importar `gui`, `http`, `graphql`, `grpc`, `sqlite` o `postgres` enlaza el adaptador correspondiente en el `.csproj`. `vela.core.di` pertenece al runtime base y utiliza fábricas tipadas generadas por el compilador.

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
