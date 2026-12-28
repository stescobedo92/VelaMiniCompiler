---
title: "Destinos y publicación"
description: "Elige el modo de distribución y la plataforma de destino."
---

# Destinos y publicación

[Compara Wasm, WASI y el runtime administrado del navegador](../examples/native-targets#portable).

Consulta los [destinos de aplicaciones y firmware](/es/overview/platforms) para probar escritorio, navegador, Android, Multiboot y ATmega2560 con la CLI local.

Consulta [Native AOT, NuGet y sitios comprimidos](/es/overview/next#targets).

`vela build` utiliza el SDK de .NET.

| Modo | Opción | Resultado |
| --- | --- | --- |
| Native AOT, predeterminado | `--mode native-aot` | Ejecutable nativo autocontenido |
| Archivo único | `--mode single-file` | Ejecutable autocontenido en un archivo |
| Dependiente del framework | `--mode framework-dependent` | Requiere el runtime de .NET |

`--mode native-aot` genera un ejecutable nativo o informa del error. Consulta los [adaptadores probados](/es/overview/next#adapters), la [guía de despliegue](/es/overview/produccion) y los [registros anidados y callbacks del perfil portable](/es/overview/next#ffi).

## Velocidad, tamaño y procesador {#native-options}

Una compilación nativa prefiere la velocidad. Dos opciones cambian lo que hace el compilador nativo:

| Opción | Efecto |
| --- | --- |
| `--optimize speed` | La predeterminada. El programa ocupa cerca de una décima parte más que sin preferencia |
| `--optimize size` | El programa más pequeño. Sus bucles llaman a las funciones cortas en vez de expandirlas |
| `--cpu x86-64-v3` | Usa AVX2 y las demás instrucciones de los procesadores fabricados desde 2015, aproximadamente. Los bucles sobre arrays de números son los que más ganan |
| `--cpu x86-64-v4` | Usa también AVX-512 |
| `--cpu native` | Usa todo lo que tiene el procesador de este equipo |

```sh
vela build . --cpu x86-64-v3
```

Sin `--cpu` el programa funciona en cualquier procesador del destino. Con esta opción, el programa se detiene al empezar en un procesador más antiguo e indica que no tiene esas instrucciones. Elígela solo si sabes dónde se va a ejecutar.

Un programa que usa el runtime de .NET se adapta solo al procesador, de modo que estas opciones necesitan `--mode native-aot`, que es el modo predeterminado salvo con `vela.core.http` y otros [adaptadores](/es/overview/next#adapters).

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
