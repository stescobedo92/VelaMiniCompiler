---
title: Instalación
description: Agrega vela al PATH mediante el código fuente o una versión de GitHub.
---

# Instalar Vela

Descarga [Vela 0.7.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.7.0). Elige el instalador o el archivo portátil completo para tu plataforma. Conserva las carpetas del runtime junto al compilador. Comprueba la versión antes de ejecutar los [proyectos de ejemplo](../examples/#setup).

~~~sh
vela --version
vela doctor
~~~

## Instalación local para desarrollo {#local-developer-install-recommended-while-hacking}

Ejecuta el comando de tu plataforma desde la raíz del repositorio clonado.

```powershell
pwsh -File .\eng\install-local.ps1
```

```bash
./eng/install-local.sh
```

En Windows, el destino es `%LOCALAPPDATA%\Vela\bin`. En macOS y Linux se usa `~/.local/lib/vela` con un enlace en `~/.local/bin/vela`. Abre una terminal nueva y comprueba la instalación.

```bash
vela --help
```

Para verificar el SDK, el catálogo firmado y los adaptadores de la instalación, ejecuta `vela doctor`. Consulta el [recorrido completo](/es/overview/support).

## Instaladores publicados {#release-installers}

GitHub Actions genera los siguientes formatos para versiones etiquetadas.

| Plataforma | Paquetes |
| --- | --- |
| Windows | `.msi`, asistente `-setup.exe` y `.zip` portátil |
| macOS | `.pkg`, `.dmg` y `.tar.gz` portátil |
| Linux | `.deb`, `.rpm` y `.tar.gz` portátil |

La distribución incluye `runtime/`, los adaptadores de interfaz, HTTP, gRPC, SQLite, PostgreSQL, DuckDB y YAML, el catálogo de capacidades y `global.json`.

Consulta [instaladores y firma](/es/release/installers) para conocer los requisitos y la configuración del PATH.

## Requisitos para compilar desde el código fuente {#prerequisites-for-building-from-source}

- SDK de .NET compatible con `global.json`, que fija 10.0.201 con avance permitido a una banda de características posterior de .NET 10.
- Herramientas de Native AOT de la plataforma para generar binarios nativos.
