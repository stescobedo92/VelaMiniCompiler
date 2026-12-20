---
title: Ejemplos
description: Programas del repositorio para explorar las capacidades de Vela.
---

# Ejemplos

Para ejecutar un archivo individual, usa este comando.

```powershell
vela run examples/api-rest.vela
```

| Ejemplo | Tema |
| --- | --- |
| `void-functions.vela` | Consola y funciones auxiliares con retorno `Void` |
| `ui-studio.vela` | Diseño de ventanas, menús y listas |
| `ui-rich-controls.vela` | Control deslizante, texto multilínea, números y selección única |
| `api-rest.vela` | Servidor REST local |
| `collections-advanced.vela` | Mapas ordenados, multivalor y LRU, Trie y UnionFind |
| `dependency-injection.vela` | Raíz de composición y ámbitos al estilo de Microsoft DI |
| `api-swagger.vela` | API que comprueba su documento OpenAPI y Swagger |
| `ui-workspace.vela` | Pestañas, paneles, árbol y temporizador |
| `api-graphql.vela` | GraphQL sobre HTTP |
| `api-grpc.vela` | Operación unaria de gRPC y cliente |
| `packages/vela-cli-app` | `vela.std.cli` |
| `packages/vela-http-app` | Paquete anterior de cliente HTTP sin cifrado |

En los [tutoriales](/es/examples/) encontrarás programas de dificultad progresiva, con la salida esperada. Cubren flujo de control, registros, `match`, archivos JSON, SQLite parametrizado, rutas REST con autorización, concurrencia estructurada, paquetes, interoperabilidad nativa y depuración.

Para verificar una interfaz gráfica sin pantalla o en integración continua, usa el modo de prueba.

```powershell
$env:VELA_UI_HEADLESS = '1'
vela run examples/ui-rich-controls.vela
```
