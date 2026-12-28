---
title: "Instaladores y firma"
description: "Formatos instalables, contenido de los paquetes y firma de versiones."
---

# Instaladores y firma

Una etiqueta de versión como `v0.5.0` inicia el flujo **Release compiler**. La ejecución manual mediante `workflow_dispatch` permite compilar sin publicar.

## Distribución {#layout}
Los instaladores y los archivos portátiles de la rama de desarrollo incluyen los siguientes elementos.

- `vela` o `vela.exe`, el compilador.
- `vela-lsp` o `vela-lsp.exe`, el servidor de lenguaje para editores.
- `vela-dap` o `vela-dap.exe`, el [adaptador de depuración](/es/guides/debugging).
- `runtime/`, el proyecto de ejecución base.
- `ui-runtime/`, `http-runtime/`, `grpc-runtime/`, `sqlite-runtime/` y `postgres-runtime/`, los adaptadores.
- `eng/capabilities/vela-capabilities.json`, el catálogo firmado.
- `global.json`, la selección del SDK.

## Firma {#signing}
El entorno protegido `release` de GitHub conserva los secretos de plataforma. Las versiones etiquetadas pueden publicarse aunque falten credenciales de firma, con una advertencia, `SHA256SUMS` y atestaciones. La publicación manual `publish=true` requiere `sign=true`. Consulta los comandos y la tabla de secretos en `docs/releasing.md` del repositorio.
