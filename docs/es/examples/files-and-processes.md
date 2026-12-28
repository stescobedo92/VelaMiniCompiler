---
title: "Informes, mensajes y herramientas locales"
description: "Lee y escribe archivos, convierte texto, comprueba la integridad de un mensaje y captura la salida de un comando externo."
---

# Informes, mensajes y herramientas locales

Empieza en una [copia nueva de los ejemplos](./#setup). Los programas usan el directorio actual o crean su propio espacio temporal.

## Conservar un informe o descartar archivos temporales {#files}

El primer programa **crea o reemplaza** `vela-report.json` en el directorio actual. Ejecútalo donde ese nombre esté libre. Escribe un objeto JSON, lo vuelve a leer e imprime `Vela: valid`. La clase recibe el título y el resultado de la comprobación sintáctica. Para entradas externas, [valida el registro completo](./data-formats) antes de leer sus campos.

~~~sh
vela run examples/file-json-report.vela
vela run examples/io-workspace.vela
~~~

::: code-group

<<< @/../examples/file-json-report.vela [file-json-report.vela]

<<< @/../examples/io-workspace.vela [io-workspace.vela]

:::

El segundo programa añade `complete` y cuenta un archivo. El tamaño en bytes puede variar según los saltos de línea. `defer` programa la eliminación del directorio temporal al salir de la función.

## Transformar texto y verificar un mensaje {#message}

~~~sh
vela run examples/core-text-math.vela
vela run examples/secure-message.vela
~~~

::: code-group

<<< @/../examples/core-text-math.vela [core-text-math.vela]

<<< @/../examples/secure-message.vela [secure-message.vela]

:::

Los tres primeros resultados son `VELA`, `42` y `9`. La muestra aleatoria y los milisegundos transcurridos varían. Si falta `VELA_SAMPLE` la etiqueta de entorno es `local`. La cadena recortada tiene longitud `12`.

El segundo ejemplo calcula dos veces el mismo HMAC, comprueba la igualdad y lee el ID `42`. Su última línea, `64`, cuenta los bytes del texto hexadecimal. El prefijo impreso y la clave literal son datos de demostración. El receptor debe comparar la etiqueta completa recibida con la calculada sobre los bytes acordados. Mantén las claves de la aplicación fuera del código fuente.

## Limitar un proceso hijo {#process}

~~~sh
vela run examples/system-exec.vela
vela run examples/packages/vela-server-tool -- --json
~~~

::: code-group

<<< @/../examples/system-exec.vela [system-exec.vela]

<<< @/../examples/packages/vela-server-tool/vela.toml [vela.toml]

<<< @/../examples/packages/vela-server-tool/src/main.vela [main.vela]

:::

Compara la versión impresa con `dotnet --version` en el mismo directorio. El primer programa busca el ejecutable en `PATH`, pasa argumentos separados y limita la ejecución a cinco segundos y 65 536 bytes de salida. Devuelve `1` si falta el ejecutable, `2` al agotar el tiempo y `3` al truncar la salida. En los demás casos devuelve el código del proceso hijo.

El límite de tiempo incluye la salida. Un programa puede terminar y dejar en segundo plano un proceso que mantiene la salida abierta. Entonces `system.exec` espera hasta el límite. El resultado tiene `timed_out` con el valor `true`, `exit_code` con el valor `-1` y lo que se escribió hasta ese momento. Ese proceso puede continuar. Para iniciar uno sin esperar, envía su salida y sus errores a un archivo. Si es el propio programa el que sigue en marcha al llegar al límite, terminarlo puede llevar un segundo más. En un servidor con todos sus hilos ocupados, un proceso que termina a tiempo también puede tener `timed_out`, sin toda su salida, si ningún hilo quedó libre para leerla.

El paquete añade [análisis de argumentos y registros estructurados](./project-tools). La ruta que aparece en el registro pertenece a un directorio temporal que se elimina al terminar. Usa un ejecutable de confianza en una ruta de búsqueda controlada.
