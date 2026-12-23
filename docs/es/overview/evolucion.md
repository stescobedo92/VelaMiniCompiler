---
title: Evolución del compilador
description: Cambios de la rama de desarrollo, alcance implementado y trabajo pendiente en lenguaje, HTTP, datos, herramientas y destinos.
lang: es-MX
---

# Evolución del compilador

Consulta la [guía de 0.7.0](./next) y los [cambios desde 0.6.0](https://github.com/stescobedo92/VelaMiniCompiler/compare/v0.6.0...v0.7.0). Los números de bloque son objetivos de planificación.

## Funcionalidades de Vela 0.7.0 {#cambios-disponibles-en-el-codigo-de-desarrollo}

Los [ejemplos de desarrollo](./development) se ejecutan desde el repositorio. ✅ indica una prueba reproducible para ese caso concreto. 🟡 identifica un límite del soporte actual. ⬜ marca el criterio que aún debe cumplirse para cerrar el bloque.

| Funcionalidad | Estado comprobado | Límite actual |
| --- | --- | --- |
| Visibilidad | ✅ [Tipos, campos, métodos y módulos](./development#projects) | 🟡 0.7.0 exige nombres únicos de tipos y constantes. Los [espacios de nombres por módulo](./modulos#type-namespaces) están listos para la próxima versión. |
| Compilación incremental | ✅ [Dependencias externas e invalidación transitiva](./release-06#build) | 🟡 En 0.7.0 las declaraciones globales pueden exigir análisis completo. La [caché guardada de cuerpos de función](./development#body-cache) está lista para la próxima versión. |
| Editor | ✅ Definición, referencias y renombrado entre archivos del paquete | 🟡 Falta ampliar la cobertura de refactorizaciones y dependencias externas. |
| GraphQL | 🟡 0.7.0 devuelve texto JSON para una sintaxis reducida. El [esquema tipado con lotes, suscripciones y límites](../guides/graphql) está listo para la próxima versión. | 🟡 Sin interfaces, directivas propias ni suscripciones por WebSocket. |
| gRPC | 🟡 0.7.0 intercambia texto por un único método compartido. Los [mensajes tipados, las cuatro clases de métodos y el cliente](../guides/grpc) están listos para la próxima versión. | 🟡 Sin importación de `.proto`, reflexión, reintentos ni certificados de cliente. |
| JSON | ✅ [Listas y registros anidados](./development#data) con validación y esquemas OpenAPI | 🟡 Sin ciclos, campos opcionales ni registros genéricos. |
| SQL | ✅ [Contratos en vivo para tres motores y validación previa a una escritura](./next#data) | 🟡 Sin validación de índices, claves foráneas ni valores predeterminados. |
| Native AOT | ✅ [HTTP, SQLite, PostgreSQL, gRPC, YAML, DuckDB, GUI y llamadas NuGet estáticas](./next#adapters) | 🟡 Comprueba recorte y dependencias nativas en cada destino y paquete. |
| C y C++ | ✅ [Enlaces persistentes, entrada y salida anidada y liberación explícita](./next#ffi) | ℹ️ El cliente debe conservar el contexto de un callback. |
| WebAssembly | ✅ [Navegador con runtime administrado o AOT y perfil portable con WASI](./next#targets) | 🟡 El navegador no admite todos los adaptadores del sistema. |
| Aplicaciones | ✅ [Una sola fuente para la web, Android y el escritorio](../guides/apps), con datos sin conexión y pruebas (después de 0.7.0) | 🟡 Formularios, listas y páginas. Quedan iOS y la ejecución en un teléfono ARM64. |
| Kernel y controladores | ✅ [Multiboot, COM1, teclado PS/2, PIT y VGA en QEMU](./platforms#kernel) | 🟡 Un solo espacio de direcciones, con consulta periódica. |
| Tiempo real | ✅ [Análisis de límites y simulación del ATmega2560](./platforms#time) | 🟡 El plazo físico depende de la placa y del reloj. |

## Límites de las nuevas interfaces

Las pruebas cubren casos definidos en [el informe de producción](./produccion). Los nombres de versión son objetivos de planificación. Para medir tu programa utiliza `vela bench` y `vela profile` con el [procedimiento de medición](./development#metrics).

## Plan de trabajo y criterio de cierre

| Bloque | Implementación disponible | Para cerrar el bloque |
| --- | --- | --- |
| 0.6 · Proyectos | ✅ [Vigilancia de dependencias, invalidación y medición con 513 funciones](./release-06#build) | ✅ Los [espacios de nombres de tipos](./modulos#type-namespaces) y la [caché persistente por declaración](./development#body-cache) están listos para la próxima versión. |
| 0.7 · Web | ✅ [Controladores, filtros síncronos y asíncronos, rutas asíncronas, JWT, roles, CORS, límites, TLS y WebSockets](./development#web) | ✅ Las [políticas por recurso, la rotación de claves y las pruebas de carga y cancelación](../guides/protect-api) están listas para la próxima versión. |
| 0.8 · Datos | ✅ [Deriva de esquema y recuperación de migraciones con promoción de réplica PostgreSQL](./next#recovery) | 🟡 Orquestación del clúster y replicación duradera a cargo del operador. |
| 0.9 · Arquitectura | ✅ [Operaciones de expresión, conversiones, llamadas y regiones de control compartidas](./next#ir) | 🟡 Separar la resolución de tipos restante de la generación de C#. |
| 1.0 · Estabilidad | ✅ [Contratos y actualizaciones compatibles en Windows x64 y Linux x64](./next#ffi), la [gramática completa](../language/grammar) y el [modelo de memoria](../language/specification#memory) | 🟡 Comprobar las actualizaciones nativas en otros destinos. |
| 1.1 · Interoperabilidad | ✅ [Callbacks reutilizables con contexto y retorno de registros anidados en la ABI portable](./next#ffi), con [registros en los callbacks y llamadas desde varios hilos](../examples/native-targets#callback-records) después de 0.7.0 | ℹ️ Los registros portables contienen números, `Bool` y otros registros. El texto y las listas usan `public ffi fn`. |
| 1.2 · Lenguaje | ✅ [YAML tipado con registros genéricos, mapas, listas, arreglos y opcionales](./next#yaml), con [varios documentos, alias y etiquetas estándar](../examples/data-formats#yaml-documents) después de 0.7.0 | ℹ️ Se rechazan las etiquetas de otros tipos y las claves complejas. |
| 1.3 · Destinos | ✅ [Sitios de navegador comprimidos, adaptadores nativos y bloqueos NuGet por destino](./next#targets) y [aplicaciones en Chromium, Firefox y WebKit, y en el escritorio de Windows y Linux](../guides/apps#limits) | 🟡 Comprobar macOS, teléfonos ARM64, iPhone y cada paquete externo. |
| 2.0 · Sistemas | ✅ [Bitcode LLVM de aplicación, movimientos de registros portables, préstamos de flujos y agregados](./next#loans) | 🟡 LLVM autónomo aún cubre un subconjunto. La verificación de préstamos es explícita. |

## Dónde seguir los cambios

Consulta el [historial de versiones](/es/release/changelog), el [estado de las verificaciones](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) y los [ejemplos de la versión publicada](/es/examples/). Los bloques de los dos tutoriales se importan de los archivos de ejemplo al generar el sitio. Si cambian esos archivos, el flujo de GitHub Pages vuelve a construir la documentación.
