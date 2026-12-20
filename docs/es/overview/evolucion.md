---
title: Evolución del compilador
description: Cambios de la rama de desarrollo, alcance implementado y trabajo pendiente en lenguaje, HTTP, datos, herramientas y destinos.
lang: es-MX
---

# Evolución del compilador

Esta página sigue la evolución desde [v0.5.0](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.5.0) hasta [master](https://github.com/stescobedo92/VelaMiniCompiler/compare/v0.5.0...master). Los números que aparecen en la planificación son objetivos propuestos. No fijan fechas, compatibilidad ni la versión de un instalador futuro.

## Cambios disponibles en el código de desarrollo

| Área | Qué cambió | Cómo comprobarlo |
| --- | --- | --- |
| Archivos | Descubrimiento recursivo de `src/` y `tests/`, análisis aislado por unidad y diagnósticos con ruta y línea originales | [Inventario](./modulos) y [pruebas de paquetes](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Backend.Tests/ProjectTests.cs) |
| Módulos | Índice semántico previo a la emisión, alias por archivo para módulos locales, ámbitos de funciones, visibilidad y detección de ciclos | Dos módulos pueden declarar una misma función. Una llamada a una función privada desde otro archivo falla. |
| Tiempo de compilación | Caché de sintaxis en sesiones de vigilancia y búsqueda binaria al mapear posiciones a documentos | `vela test . --watch` y prueba de reutilización con cambio de símbolo |
| Herramientas | `doctor`, `workspace check`, `workspace test`, `workspace build` y `publish` como alias de `build` | [Dos proyectos con un manifiesto](./modulos#verificar-varios-proyectos) |
| HTTP | `http.route`, `HttpRequest`, `http.response`, `http.created`, parámetros de ruta y consulta, cabeceras y respuestas sin cuerpo | [API CRUD](./tareas) y [pruebas de rutas](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Http.Runtime.Tests/RequestRouteTests.cs) |
| JSON | Metadatos generados para registros planos, lectura estricta, validaciones `@required` y `@max_length` en campos de texto | [Contratos de entrada](./tareas#contratos-de-entrada-y-salida) |
| OpenAPI | Esquemas de registros y arreglos, estados declarados, ejemplos JSON, parámetros de ruta y consultas enteras desde Swagger UI | `GET /swagger/v1/swagger.json` y [respuesta real con sangría](./support#swagger) en `/swagger` |
| Datos | `query_one<T>`, `begin`, `commit` y `rollback` en SQLite y PostgreSQL. El cierre libera la transacción pendiente. | [Pruebas ejecutables en ambos motores](./support#transactions) |
| Distribución | Catálogo firmado y proyectos de los adaptadores incluidos en la preparación del SDK. El publicador informa del modo efectivo. | `vela doctor`, compilación de la API y [revisión de despliegue](./produccion) |

## Límites de las nuevas interfaces

- **Módulos.** La resolución de nombres por módulo cubre funciones. Los tipos y las constantes siguen compartiendo espacio de nombres. Los miembros de un workspace mantienen sus propios archivos de bloqueo.
- **HTTP.** Los verbos admitidos en `http.route` son `GET`, `POST`, `PUT`, `PATCH` y `DELETE`. Las rutas aceptan segmentos literales o parámetros obligatorios como `{id}`. Los manejadores de esta interfaz son síncronos. `http.created` exige una ruta local codificada. Las rutas anteriores con retorno `Text` conservan su contrato.
- **JSON.** Se admiten campos `Text`, `Bool`, `Int`, `UInt`, `Long`, `Float`, `Double` y `Decimal`. La validación del registro ocurre al leerlo. Los errores de validación producen `None`. La construcción directa de un registro no ejecuta un validador general.
- **Datos.** Los argumentos de consulta siguen siendo `List<Text>` y la forma del resultado se comprueba en ejecución. Usa una consulta acotada que devuelva como máximo una fila. Las transacciones son por conexión, sin anidación. Ejecuta las migraciones antes de abrirlas. Revertir una transacción no desinstala una migración.
- **Publicación.** La presencia de un adaptador y su compilación no sustituyen una prueba en cada sistema, motor y destino. La [matriz de evidencia](./produccion) identifica las comprobaciones realizadas.

## Plan de trabajo y criterio de cierre

| Objetivo propuesto | Avance y trabajo pendiente | Evidencia necesaria para cerrar |
| --- | --- | --- |
| 0.6 · Proyectos | Base multifichero implementada. Faltan ámbitos completos para tipos, visibilidad de miembros, análisis incremental de dependencias y paridad del editor. | Pruebas de navegación y renombrado entre archivos, invalidación transitiva y medición sobre proyectos grandes. |
| 0.7 · Web | Rutas, respuestas y contratos implementados para el alcance anterior. Quedan controladores declarativos, middleware asíncrono, autenticación JWT, roles, CORS, límites de frecuencia, TLS configurable y WebSockets. | Pruebas de permisos, cancelación, errores, concurrencia, interoperabilidad y carga. |
| 0.8 · Datos | Primera lectura tipada y transacciones. Pendientes parámetros tipados, consultas de varias filas tipadas, E/S asíncrona según proveedor, migraciones reversibles, constructor de consultas y más motores. | Integración con motores reales, concurrencia, reintentos, reversión y recuperación. |
| 0.9 · Arquitectura | El índice de módulos separa una parte de la resolución. Queda extraer el resto de la semántica del emisor y definir representaciones intermedias de alto y medio nivel, HIR y MIR. | Pruebas de equivalencia entre ejecución y publicación, y mediciones reproducibles de optimización. |
| 1.0 · Estabilidad | Faltan una especificación versionada, garantías de compatibilidad, suite de conformidad, auditoría de dependencias integrada, correcciones automáticas, actualización del SDK, perfiles, benchmarks y pruebas paralelas. | Matriz de versiones, regresiones, migraciones y criterios documentados de soporte. |
| 1.1 · Interoperabilidad | Existe una ABI C limitada. Queda ampliar la interoperabilidad nativa y diseñar consumo de paquetes NuGet desde Vela. | Pruebas con consumidores reales y contratos de propiedad de recursos. |
| 1.2 · Lenguaje y biblioteca | Pendientes nuevos tipos de bytes, fechas, UUID, vistas de memoria, SIMD, métodos de registros, restricciones genéricas y bibliotecas de streams, compresión, expresiones regulares, CSV, XML y YAML. | Especificación por tipo, casos límite, rendimiento y pruebas multiplataforma. |
| 1.3 · Destinos | WebAssembly sigue siendo experimental. Queda ampliar la cobertura AOT de adaptadores y verificar los destinos por plataforma. | Ejecutables probados en destino y tamaños y tiempos registrados. |
| 2.0 · Sistemas | Backend LLVM y un modelo de propiedad y préstamos de memoria siguen en evaluación. | Prototipos, decisiones de semántica y pruebas de seguridad de memoria antes de prometer garantías. |

## Dónde seguir los cambios

Consulta el [historial de versiones](/es/release/changelog), el [estado de las verificaciones](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) y los [ejemplos de la versión publicada](/es/examples/). Los bloques de los dos tutoriales se importan de los archivos de ejemplo al generar el sitio. Si cambian esos archivos, el flujo de GitHub Pages vuelve a construir la documentación.
