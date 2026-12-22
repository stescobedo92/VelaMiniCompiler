---
title: "Destinos y publicación"
description: "Elige el modo de distribución y la plataforma de destino."
---

# Destinos y publicación

[Compara Wasm, WASI y el runtime administrado del navegador](../examples/native-targets#portable).

Consulta los [destinos de aplicaciones y firmware](/es/overview/platforms) para probar escritorio, navegador, Android, Multiboot y ATmega2560 con la CLI local.

Consulta [Native AOT, NuGet y sitios comprimidos](/es/overview/next#targets) en Vela 0.7.0.

`vela build` utiliza el SDK de .NET.

| Modo | Opción | Resultado |
| --- | --- | --- |
| Native AOT, predeterminado | `--mode native-aot` | Ejecutable nativo autocontenido |
| Archivo único | `--mode single-file` | Ejecutable autocontenido en un archivo |
| Dependiente del framework | `--mode framework-dependent` | Requiere el runtime de .NET |

En Vela 0.7.0, `--mode native-aot` genera un ejecutable nativo o informa del error. Consulta los [adaptadores probados](/es/overview/next#adapters), la [guía de despliegue](/es/overview/produccion) y los [registros anidados y callbacks del perfil portable](/es/overview/next#ffi).

## Identificadores de runtime y alias {#runtime-identifiers-and-aliases}
`--target` acepta identificadores como `win-x64` y `linux-arm64` y los alias `windows`, `linux`, `macos`, `wasm`, `wasm32` y `wasi`. `vela targets` indica los destinos disponibles y la compatibilidad de Native AOT con el equipo.

```powershell
vela targets
vela build . --target windows
vela build . --target linux-x64 --mode framework-dependent
```

La compilación Native AOT entre sistemas operativos se rechaza antes del enlace. Utiliza un equipo o trabajo de CI con el mismo sistema de destino, o un modo portátil. La extensión de la biblioteca sigue el RID de destino, incluida `.dylib` en macOS.

## WebAssembly experimental {#webassembly-experimental}
Instala la carga de trabajo experimental de .NET WebAssembly y configura `VELA_WASM_EXPERIMENTAL=1`. Este destino se ofrece para evaluación. Los destinos admitidos para publicación son los de escritorio y servidor.

## Compilaciones incrementales {#incremental-builds}
`run` y `build` conservan espacios de trabajo por programa en la [caché de compilación](/es/reference/cli). Si el código generado, proyecto, `global.json`, fuentes de runtime y artefactos no cambiaron, se omite la invocación al SDK. `vela clean` elimina la caché y `vela watch` repite las comprobaciones al guardar.

Con un archivo individual, sin modo explícito y sin activar la carga experimental, `vela build archivo.vela --target wasm32` y `--target wasi` usan Clang. Consulta [los ejemplos portables](/es/overview/release-06#wasm) para distinguir esta ruta de la carga experimental de .NET. YAML también admite [publicación nativa](/es/overview/release-06#data).
