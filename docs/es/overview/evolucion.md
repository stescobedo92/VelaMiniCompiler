---
title: Evolución del compilador
description: Cambios de la rama de desarrollo, alcance implementado y trabajo pendiente en lenguaje, HTTP, datos, herramientas y destinos.
lang: es-MX
---

# Evolución del compilador

Consulta la [guía de la versión 0.6.0](./release-06) y los [cambios desde 0.5.0](https://github.com/stescobedo92/VelaMiniCompiler/compare/v0.5.0...v0.6.0). Las filas agrupan funciones relacionadas. Los números de bloque son objetivos de planificación.

## Cambios disponibles en el código de desarrollo

Los [ejemplos de desarrollo](./development) se ejecutan desde el repositorio. ✅ indica una prueba reproducible para ese caso concreto. 🟡 identifica un límite del soporte actual. ⬜ marca el criterio que aún debe cumplirse para cerrar el bloque.

| Funcionalidad | Estado comprobado | Límite actual |
| --- | --- | --- |
| Visibilidad | ✅ [Tipos, campos, métodos y módulos](./development#projects) | 🟡 Los nombres de tipos y constantes siguen siendo únicos en toda la compilación. |
| Compilación incremental | ✅ [Dependencias externas e invalidación transitiva](./release-06#build) | 🟡 Las declaraciones globales pueden exigir análisis completo. |
| Editor | ✅ Definición, referencias y renombrado entre archivos del paquete | 🟡 Falta ampliar la cobertura de refactorizaciones y dependencias externas. |
| JSON | ✅ [Listas y registros anidados](./development#data) con validación y esquemas OpenAPI | 🟡 Sin ciclos, campos opcionales ni registros genéricos. |
| SQL | ✅ [SQL verificado, uniones, agrupación y reversión de migraciones](./release-06#sql) | 🟡 El esquema declarado puede diferir de la base real. |
| Native AOT | ✅ [HTTP, SQLite](./development#aot) y [YAML](./release-06#data) | 🟡 GUI, gRPC, PostgreSQL, DuckDB y NuGet aún requieren el runtime. |
| C y C++ | ✅ [C17 y C++17 con seis tipos escalares y registros planos](./release-06#portable) | 🟡 Sin propiedad compartida de memoria dinámica en la ABI portable. |
| WebAssembly | ✅ [1.000 entradas en Chrome y Node y comando WASI Preview 1](./release-06#wasm) | 🟡 Subconjunto experimental sin asignación dinámica. |

## Límites de las nuevas interfaces

Las pruebas cubren casos definidos en [el informe de producción](./produccion). Los nombres de versión son objetivos de planificación. Para medir tu programa utiliza `vela bench` y `vela profile` con el [procedimiento de medición](./development#metrics).

## Plan de trabajo y criterio de cierre

| Bloque | Implementación disponible | Para cerrar el bloque |
| --- | --- | --- |
| 0.6 · Proyectos | ✅ [Vigilancia de dependencias, invalidación y medición con 513 funciones](./release-06#build) | ⬜ Espacios de nombres de tipos y caché persistente por declaración. |
| 0.7 · Web | ✅ [Controladores, filtros síncronos y asíncronos, rutas asíncronas, JWT, roles, CORS, límites, TLS y WebSockets](./development#web) | ⬜ Políticas por recurso, rotación de claves y pruebas sostenidas de carga y cancelación. |
| 0.8 · Datos | ✅ [Tres motores, esquema, rangos, uniones, agrupaciones, asincronía y lotes atómicos](./release-06#sql) | ⬜ Comparación con el esquema real, gramática por motor y conmutación distribuida. |
| 0.9 · Arquitectura | ✅ [Análisis de tipos portable separado, HIR, MIR con flujo de control, constantes y LLVM](./release-06#portable) | ⬜ Compartir la capa semántica con todo el backend administrado. |
| 1.0 · Estabilidad | ✅ [76 ejemplos históricos](./release-06#verify), auditoría, [perfiles y límite de asignaciones](./release-06#build) | ⬜ Especificación normativa completa, compatibilidad binaria y mediciones sostenidas. |
| 1.1 · Interoperabilidad | ✅ [Bloqueo transitivo de NuGet](./release-06#lock), llamadas estáticas y [registros C/C++](./release-06#portable) | ⬜ Funciones de retorno, estructuras anidadas y propiedad entre runtimes. |
| 1.2 · Lenguaje | ✅ [UUID, fechas, bytes, XML, YAML, regex, SIMD y streams asíncronos](./release-06#data), métodos de registro | ⬜ Los formatos tienen límites. Falta deserialización YAML tipada general. |
| 1.3 · Destinos | ✅ [WebAssembly en navegador y WASI](./release-06#wasm), HTTP, SQLite y YAML nativos | ⬜ Más navegadores, adaptadores, plataformas y garantías de ABI estable. |
| 2.0 · Sistemas | ✅ [Flujo de control comprobado en LLVM](./release-06#portable) y [análisis del cierre de streams entre funciones](./release-06#resources) | ⬜ LLVM para todo el lenguaje, modelo de memoria y verificación de movimientos, préstamos y tiempos de vida. |

## Dónde seguir los cambios

Consulta el [historial de versiones](/es/release/changelog), el [estado de las verificaciones](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) y los [ejemplos de la versión publicada](/es/examples/). Los bloques de los dos tutoriales se importan de los archivos de ejemplo al generar el sitio. Si cambian esos archivos, el flujo de GitHub Pages vuelve a construir la documentación.
