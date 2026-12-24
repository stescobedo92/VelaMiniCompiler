---
title: Panorama general · Alcance y soporte
description: Qué aplicaciones se pueden construir con Vela, qué se ha comprobado y qué límites hay que tener en cuenta para producción.
lang: es-MX
---

# Panorama general

Busca un [ejemplo completo por tarea](../examples/) o consulta las [novedades de Vela 0.11.0](../release/changelog#v0-11-0) y los [destinos de aplicaciones y firmware](./platforms).

Vela compila archivos `.vela` a C# y usa el SDK de .NET para producir el ejecutable o la biblioteca. Puedes construir una herramienta de consola, una aplicación de escritorio y un servicio HTTP con el mismo lenguaje. El tipo de aplicación determina qué componentes debes distribuir.

Consulta los [ejemplos de integración](./development) para probar controladores, JSON anidado, SQL tipado, paquetes NuGet, Native AOT con SQLite y el subconjunto LLVM y WebAssembly.

En el compilador local puedes seguir el recorrido de un [registro desde Vela hasta C y C++](./next#ffi), probar la [propiedad de un inventario](./next#loans) y comparar [el mismo paquete en Native AOT y WebAssembly](./next#adapters). Cada ejemplo indica los requisitos y cómo verificar el resultado.

::: tip Cómo leer esta sección
Instala [Vela 0.11.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.11.0) y usa los [ejemplos de esa versión](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.11.0/examples). Conservamos las guías de [0.7.0](./next) y [0.6.0](./release-06) y las [pruebas de compatibilidad](./support) para comparar versiones. Consulta los [límites actuales](./evolucion).
:::

## Estado de la verificación

En Windows x64 se verificaron dos entregas distintas, una CLI de inventario compilada con Native AOT y una API HTTP con SQLite publicada para el runtime de .NET y también como [ejecutable nativo](./development#aot). La API ejecutó el **100 % de las sentencias de las rutas y del repositorio** en sus pruebas. La [tabla de cobertura y límites](./produccion#como-interpretar-el-100) explica qué falta para evaluar una puesta en producción.

## Qué puedes construir

| Aplicación | Ejemplos de 0.11.0 | Qué evaluar al desplegar |
| --- | --- | --- |
| CLI, procesos por lotes y utilidades | [Archivos, JSON, colecciones y procesos](/es/reference/core-modules), argumentos y pruebas | Permisos de archivos, límites de entrada y publicación nativa por plataforma |
| Servicios internos y API REST | [HTTP](/es/guides/rest), [Swagger](/es/guides/swagger), [inyección de dependencias](/es/guides/dependency-injection), GraphQL y gRPC | Runtime de .NET, autenticación, transporte, límites, registros y carga |
| Aplicaciones con persistencia | [SQLite, PostgreSQL y DuckDB](/es/guides/data), parámetros SQL y migraciones | Bloqueos, pool, transacciones, recuperación y compatibilidad de esquema |
| Aplicaciones de escritorio | [Ventanas, formularios, eventos y controles](/es/guides/gui) | Compatibilidad del sistema gráfico, accesibilidad y distribución por plataforma |
| Integraciones nativas | [Bibliotecas compartidas y ABI C](/es/guides/native-interop) | Tipos admitidos, propiedad de recursos y prueba contra el consumidor real |
| Formatos y E/S binaria | [YAML tipado, JSON anidado, XML, flujos y SIMD](../examples/data-formats) | Límites de estructura, profundidad, tamaño y codificaciones inválidas |
| Aplicaciones de navegador | [Aplicación sin conexión](../guides/apps#offline), [inventario](./platforms#web), [Wasm portable y administrado](../examples/native-targets#portable) | Diferencias de arranque, dependencias del navegador y tamaño de descarga |
| Aplicaciones Android | [APK de inventario](./platforms#android) | Probado en emulador x86-64 API 35. ARM64 solo se compiló de forma cruzada. Usa tu propia clave para distribuir. |
| Sistemas experimentales | [Terminal Multiboot](./platforms#kernel) y [filtros periódicos](./platforms#time) | QEMU y simavr. Quedan fuera los plazos de hardware, los sistemas operativos generales y los drivers del anfitrión. |

**Para elegir un primer proyecto**, empieza por una CLI con entradas acotadas o un servicio de uso interno. Para un servicio público, aplica la [guía de producción](./produccion). Vela 0.11.0 incluye [aplicaciones de escritorio, WebAssembly y Android, un kernel x86 y firmware para ATmega2560](./platforms). Las pruebas con simuladores cubren configuraciones concretas. La temporización física sigue pendiente de verificación.

## Alcance del compilador

- **Lenguaje.** [Tipos, funciones, genéricos, registros, interfaces y patrones](/es/language/tour), `Option`, `Result` y comprobaciones de operaciones aritméticas e índices. Algunas comprobaciones se ejecutan al correr el programa.
- **Herramientas.** [CLI](/es/reference/cli), formato, análisis, pruebas, cobertura de sentencias, documentación, servidor de lenguaje y [depuración](/es/guides/debugging). El alcance de la navegación del editor puede diferir del de la compilación de un paquete.
- **Dependencias.** [Manifiestos, dependencias locales, registro y archivo de bloqueo](/es/guides/packages). Conserva el manifiesto y el bloqueo junto con el código que despliegas.
- **Ejecución.** El compilador genera C# y utiliza bibliotecas de .NET. Las aplicaciones mantienen el modelo de memoria administrada incluso al publicar con Native AOT. El [destino y modo de publicación](/es/guides/targets) determinan si hace falta instalar un runtime.

## Qué significa el estado de soporte

| Estado | Evidencia necesaria |
| --- | --- |
| Publicado | Se distribuye en la versión indicada. Puede requerir un adaptador y requisitos de sistema. |
| Verificado | Se ejecutó una prueba identificable en la configuración descrita. El resultado se limita a ese escenario. |
| En desarrollo | Hay cambios que todavía no forman parte de la versión publicada. |
| Experimental | Existe un camino de uso con restricciones importantes, como [WebAssembly](/es/guides/targets#webassembly-experimental). |
| Pendiente | Es un objetivo de diseño. No se debe depender de él para desplegar. |

Una compilación correcta comprueba parte del contrato del programa. Para decidir si una aplicación concreta está lista para producción hay que verificar también el artefacto, los fallos y la operación del servicio.

## Recorridos prácticos

1. [Instala Vela](/es/getting-started/install) y [ejecuta un programa](/es/getting-started/first-program) de la versión publicada.
2. Prueba el [ejemplo de módulos](./modulos) para separar reglas de negocio y pruebas.
3. Sigue la [API de tareas](./tareas) desde el registro de dependencias hasta las peticiones HTTP y la persistencia.
4. Contrasta los resultados con la [lista de comprobación para producción](./produccion) y los [límites conocidos](./evolucion).
