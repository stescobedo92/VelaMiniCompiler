---
title: Evolución del compilador
description: Cambios de la rama de desarrollo, alcance implementado y trabajo pendiente en lenguaje, HTTP, datos, herramientas y destinos.
lang: es-MX
---

# Evolución del compilador

Esta página sigue la evolución desde [v0.5.0](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.5.0) hasta [master](https://github.com/stescobedo92/VelaMiniCompiler/compare/v0.5.0...master). Los números que aparecen en la planificación son objetivos propuestos. No fijan fechas, compatibilidad ni la versión de un instalador futuro.

## Cambios disponibles en el código de desarrollo

Los [ejemplos de desarrollo](./development) se ejecutan desde el repositorio. ✅ indica una prueba reproducible para ese caso concreto. 🟡 identifica un límite del soporte actual. ⬜ marca el criterio que aún debe cumplirse para cerrar el bloque.

| Funcionalidad | Estado comprobado | Límite actual |
| --- | --- | --- |
| Visibilidad | ✅ [Tipos, campos, métodos y módulos](./development#projects) | 🟡 Los nombres de tipos y constantes siguen siendo únicos en toda la compilación. |
| Compilación incremental | ✅ Caché de sintaxis e invalidación transitiva de funciones sencillas | 🟡 Hay cambios que fuerzan un análisis completo. |
| Editor | ✅ Definición, referencias y renombrado entre archivos del paquete | 🟡 Falta ampliar la cobertura de refactorizaciones y dependencias externas. |
| JSON | ✅ [Listas y registros anidados](./development#data) con validación y esquemas OpenAPI | 🟡 Sin ciclos, campos opcionales ni registros genéricos. |
| SQL | ✅ Parámetros de registros, una o varias filas, filtros, transacciones y migraciones reversibles | 🟡 El esquema real y el texto SQL se comprueban al ejecutar. |
| Native AOT | ✅ [SQLite y la API HTTP en Windows x64](./development#aot) | 🟡 Otros adaptadores como gRPC y PostgreSQL aún necesitan el runtime. |
| C y C++ | ✅ [Cabecera C, objeto nativo y consumidor C++](./development#portable) | 🟡 La nueva ABI portable intercambia enteros de 32 bits. |
| WebAssembly | ✅ Módulo sin importaciones, 1.000 resultados y dos desbordamientos comprobados en Node.js | 🟡 El destino portable sigue siendo experimental. |

## Límites de las nuevas interfaces

Las pruebas cubren casos definidos en [el informe de producción](./produccion). Los nombres de versión son objetivos de planificación. Para medir tu programa utiliza `vela bench` y `vela profile` con el [procedimiento de medición](./development#metrics).

## Plan de trabajo y criterio de cierre

| Bloque | Implementación disponible | Para cerrar el bloque |
| --- | --- | --- |
| 0.6 · Proyectos | ✅ [Módulos, miembros, editor y caché](./development#projects) | ⬜ Espacios de nombres de tipos, dependencias externas y mediciones con repositorios grandes. |
| 0.7 · Web | ✅ [Controladores, filtros síncronos y asíncronos, rutas asíncronas, JWT, roles, CORS, límites, TLS y WebSockets](./development#web) | ⬜ Políticas por recurso, rotación de claves y pruebas sostenidas de carga y cancelación. |
| 0.8 · Datos | ✅ [SQLite, PostgreSQL y DuckDB](./development#data), consultas tipadas y filtros por igualdad. Migraciones reversibles en SQLite y PostgreSQL. | ⬜ Validación SQL contra esquemas, uniones y rangos en el constructor, E/S asíncrona y recuperación concurrente. |
| 0.9 · Arquitectura | ✅ [HIR tipado, MIR y reducción de constantes](./development#portable) para enteros | ⬜ Separar la semántica del emisor para todo el lenguaje y comparar ambos backends. |
| 1.0 · Estabilidad | ✅ Gramática del subconjunto portable, pruebas de compatibilidad, auditoría, [perfil y mediciones](./development#metrics) | ⬜ Especificación completa, matriz de compatibilidad entre versiones, perfiles por función y límites de rendimiento en CI. |
| 1.1 · Interoperabilidad | ✅ [NuGet con versiones exactas](./development#nuget), llamadas estáticas y objetos para C/C++ | ⬜ Fijar dependencias transitivas y ampliar firmas, estructuras y reglas de propiedad en FFI. |
| 1.2 · Lenguaje | ✅ [UUID, fechas, bytes, SIMD, streams, XML y regex](./development#language), métodos de registro y YAML plano | ⬜ Ampliar formatos, operaciones vectoriales y flujos asíncronos. |
| 1.3 · Destinos | ✅ [WebAssembly para enteros](./development#portable) y [Native AOT con HTTP y SQLite](./development#aot) | ⬜ Validar navegador, WASI, más adaptadores y plataformas antes de declarar estabilidad. |
| 2.0 · Sistemas | ✅ Backend LLVM de enteros y [evaluación de propiedad](./development#ownership) con diagnóstico de recursos cerrados | ⬜ Flujo de control, memoria, préstamos y tiempos de vida verificados entre funciones. |

## Dónde seguir los cambios

Consulta el [historial de versiones](/es/release/changelog), el [estado de las verificaciones](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) y los [ejemplos de la versión publicada](/es/examples/). Los bloques de los dos tutoriales se importan de los archivos de ejemplo al generar el sitio. Si cambian esos archivos, el flujo de GitHub Pages vuelve a construir la documentación.
