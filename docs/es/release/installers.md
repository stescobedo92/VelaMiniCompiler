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

## Comprobar una descarga {#verify}

Cada versión tiene un archivo `SHA256SUMS`, y cada uno de sus otros archivos tiene un registro firmado del flujo y del commit que lo crearon. Los registros de los instaladores y de los archivos portátiles empiezan en la versión siguiente a la 0.14. Hasta entonces solo los tienen los ejecutables independientes. Para comprobar un archivo, instala la [CLI de GitHub](https://cli.github.com) y ejecuta:

```bash
gh attestation verify vela-0.15.0-win-x64-setup.exe --repo stescobedo92/VelaMiniCompiler \
  --source-ref refs/tags/v0.15.0
```

El comando falla si alguien cambió el archivo o si no lo creó este repositorio desde la etiqueta de esa versión. No sustituye a la firma de la plataforma: Windows y macOS siguen avisando cuando una versión no la tiene.

`vela-<versión>-<plataforma>.cdx.json` enumera los componentes de cada plataforma en formato CycloneDX, con el SHA-256 de cada archivo instalado y los paquetes que contienen los programas. Lo pueden leer las herramientas que buscan vulnerabilidades conocidas.

## Firma {#signing}
El entorno protegido `release` de GitHub conserva los secretos de plataforma. Las versiones etiquetadas pueden publicarse aunque falten credenciales de firma, con una advertencia, `SHA256SUMS` y atestaciones. La publicación manual `publish=true` requiere `sign=true` y se inicia desde la etiqueta de la versión. Consulta los comandos y la tabla de secretos en `docs/releasing.md` del repositorio.
