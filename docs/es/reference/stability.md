---
title: "Política de estabilidad"
description: "Qué mantiene compatible Vela 1.x, cómo se numeran las versiones, cómo se retira una función y cuánto tiempo recibe correcciones cada versión."
---

# Política de estabilidad

Un programa que compila con Vela 1.0 y usa solo partes estables compila y se comporta igual con cualquier versión 1.x. Las [excepciones](#exceptions) son pocas y están escritas aquí.

::: warning En vigor desde la 1.0
Vela sigue en 0.x, donde una versión menor puede romper un programa. Lee el [historial de cambios](../release/changelog) antes de actualizar. Las [condiciones para la 1.0](#conditions) aún no se cumplen.
:::

## Qué es estable {#levels}

Cada parte pública tiene uno de tres niveles. Lo que esta documentación no describe es interno.

- **Estable:** ninguna versión 1.x lo cambia de forma incompatible.
- **Preliminar:** puedes usarlo, pero una versión menor puede cambiarlo. El historial explica el cambio.
- **Interno:** cualquier versión puede cambiarlo sin aviso.

| Área | Estable | Preliminar | Interno |
| --- | --- | --- | --- |
| Lenguaje | La [gramática](../language/grammar) y los [contratos](../language/specification), con el modelo de memoria y las comprobaciones | Reglas de préstamo de `vela.core.ownership` y perfil portable LLVM | C# generado, HIR, MIR y texto de `vela ir` |
| Diagnósticos | El significado de cada código `VEL`, `VELW`, `L` y `P` | | Redacción, colores y orden de los mensajes |
| CLI | Comandos y opciones de la [referencia](./cli) (salvo los preliminares), variables `VELA_*` documentadas y códigos de salida | `ir`, `portable`, `profile`, `bench`, `repl`, `analyze` y las opciones que solo describe la [guía de rendimiento](../guides/performance-tuning) | Texto para personas y contenido de la caché de compilación |
| Paquetes | `vela.toml`, `vela.lock` versiones 1 y 2, `.vpkg` formato 1, intervalos de versiones y comprobación de firmas | Rutas y administración de `vela-registry` | Contenido de `~/.vela/cache` |
| Interoperabilidad nativa | ABI v2 y v3 de `public ffi fn`, que solo crecen | Callbacks y registros del perfil portable | La API de .NET de los ensamblados del compilador y del runtime |
| Destinos | Windows x64, Linux x64, macOS ARM64 y macOS x64 | Web, Android, Linux ARM64, WebAssembly, WASI, `kernel-x86`, `realtime-x86` y `realtime-avr` | |

### Módulos principales {#modules}

Un módulo estable conserva la firma, la clase de fallo y el comportamiento documentado de cada función.

| Nivel | Módulos |
| --- | --- |
| Estable | `vela.core`, `vela.concurrent` y, dentro de `vela.core`: `bytes`, `console`, `crypto`, `date`, `di`, `encoding`, `env`, `http`, `io`, `json`, `math`, `postgres`, `random`, `regex`, `secret`, `sqlite`, `stream`, `system`, `tcp`, `text`, `time`, `uuid` |
| Preliminar | Dentro de `vela.core`: `app`, `duckdb`, `graphql`, `grpc`, `gui`, `nuget`, `ownership`, `parallel`, `simd`, `xml`, `yaml` |

Un módulo preliminar pasa a estable en una versión menor después de seis meses sin cambios incompatibles, cuando sus límites abiertos están resueltos o aceptados. Un módulo estable nunca vuelve a preliminar dentro de 1.x.

Estable describe la compatibilidad, no la madurez. Lee [qué se ha probado](../overview/produccion) antes de desplegar. Los paquetes `vela.std.*` tienen sus propios números de versión y quedan fuera de esta política.

## Números de versión {#versions}

Desde la 1.0, Vela sigue el [versionado semántico](https://semver.org/lang/es/). El compilador, el runtime y los módulos principales comparten un solo número.

| Versión | Puede incluir | No puede incluir |
| --- | --- | --- |
| Corrección, 1.2.**3** | Correcciones, también de seguridad | Funciones nuevas, avisos nuevos, cambios de formato |
| Menor, 1.**3**.0 | Sintaxis, funciones, opciones y avisos nuevos. Cambios en partes preliminares. Funciones que pasan a obsoletas. Un cambio anunciado de la versión de .NET. | Retirar o cambiar una parte estable |
| Mayor, **2**.0.0 | Retirar partes obsoletas y otros cambios incompatibles, con una guía de migración | Cambios incompatibles sin documentar |

Una versión menor cumple además estas reglas:

- Una palabra clave nueva es contextual, como hoy lo es `with`.
- Un aviso nuevo no detiene una compilación. Con `vela vet --deny-warnings`, una versión menor puede mostrar avisos nuevos.
- `vela fmt` solo cambia su resultado en una versión menor o mayor, porque `vela fmt --check` depende de él.
- Cuando cambia un formato de archivo, el compilador nuevo sigue leyendo el anterior. Desde la 1.0, un compilador más antiguo rechaza el formato nuevo y dice el motivo.
- La velocidad y el tamaño de los programas no forman parte de la política.

### Excepciones {#exceptions}

Un cambio incompatible entra en 1.x solo por uno de estos motivos. El historial lo marca con **Breaking** y explica cómo adaptar un programa.

1. **Seguridad.** El problema no se puede cerrar sin cambiar el comportamiento.
2. **Un error frente a la documentación.** El compilador o un módulo hacía algo distinto de lo que dice su contrato.
3. **Un programa inválido.** Funcionaba por casualidad, por ejemplo con una [carrera de datos](../language/specification#memory).

## Cómo se retira una función {#deprecation}

Una función estable nunca desaparece dentro de 1.x. La sintaxis, las opciones de la CLI y las claves de `vela.toml` siguen los mismos pasos.

1. **Sustituta.** La forma nueva ya es estable.
2. **Aviso.** Una versión menor marca la forma anterior como obsoleta. El compilador muestra `VELW002` con la sustituta, y la documentación y el historial lo repiten.
3. **Las dos funcionan.** La forma anterior sigue funcionando y recibe correcciones durante el resto de 1.x.
4. **Retirada.** La siguiente versión mayor la retira, al menos seis meses después de publicarse el aviso.

Una función preliminar puede cambiar en cualquier versión menor. Cuando es posible, una versión avisa antes de retirarla.

`http.request_get`, `http.request_get_async` y `http.client_post` pasarán a obsoletas antes de la 1.0, porque devuelven el cuerpo de un error como si fuera una respuesta. Usa `request_get_detailed`, `request_get_detailed_async` y `request_send`, en ese orden.

## Versiones con soporte {#support}

| Versión | Correcciones | Seguridad | Hasta |
| --- | --- | --- | --- |
| Última menor de 1.x | Sí | Sí | La siguiente versión menor |
| Menor anterior de 1.x | No | Sí | 3 meses después de la siguiente |
| Última 1.x, cuando exista la 2.0 | Solo graves | Sí | 12 meses después de la 2.0, o cuando su versión de .NET pierda el soporte, si ocurre antes |
| 0.x, cuando exista la 1.0 | No | No | El día de la 1.0 |

Antes de la 1.0, solo recibe correcciones la última versión. [Informa de una vulnerabilidad](https://github.com/stescobedo92/VelaMiniCompiler/security/policy) en privado.

### .NET {#dotnet}

Vela usa .NET 10, que tiene soporte de Microsoft [hasta el 14 de noviembre de 2028](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). Una versión menor de 1.x puede pasar a una versión LTS más nueva, con un anuncio seis meses antes. Una versión de Vela no recibe correcciones cuando su versión de .NET pierde el soporte.

## Condiciones para la 1.0 {#conditions}

Vela 1.0 no tiene fecha. Se publica cuando se cumple todo esto:

- El compilador puede marcar una función principal como obsoleta o preliminar, y `vela vet --deny-warnings` falla cuando un programa usa una.
- `vela.toml` puede nombrar la versión de Vela más antigua que acepta un proyecto.
- El compilador rechaza un formato más nuevo de `vela.lock` o `.vpkg` con un mensaje claro.
- Las pruebas ejecutan programas de todas las versiones desde la 0.8.1, comparan sus resultados y detectan una firma distinta en un módulo estable.
- Las bibliotecas nativas pasan la prueba de actualización en cada destino estable.
- Cada límite abierto de un módulo estable está resuelto o aceptado por escrito.
- Pasan 60 días y dos versiones sin un cambio incompatible en una parte estable.
- Un servicio HTTP con SQLite funciona 30 días sin fallos ni crecimiento de memoria.
- Una persona ajena al proyecto revisa `crypto`, `http` y la comprobación de paquetes, y no queda abierto ningún hallazgo grave.

Los instaladores firmados no son una condición. Las notas de la versión dicen cuándo no están firmados.
