---
title: Instalación
description: Agrega vela al PATH mediante el código fuente o una versión de GitHub.
---

# Instalar Vela

Descarga [Vela 0.11.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.11.0). Elige el instalador o el archivo portátil completo para tu plataforma. Conserva las carpetas del runtime junto al compilador. Comprueba la versión antes de ejecutar los [proyectos de ejemplo](../examples/#setup).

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

Para verificar el SDK, el catálogo firmado, los adaptadores y el enlazador de C++, ejecuta `vela doctor`. Consulta el [recorrido completo](/es/overview/support).

## Instaladores publicados {#release-installers}

GitHub Actions genera los siguientes formatos para versiones etiquetadas.

| Plataforma | Paquetes |
| --- | --- |
| Windows | `.msi`, asistente `-setup.exe` y `.zip` portátil |
| macOS | `.pkg`, `.dmg` y `.tar.gz` portátil |
| Linux | `.deb`, `.rpm` y `.tar.gz` portátil |

La distribución incluye `runtime/`, los adaptadores de interfaz, HTTP, gRPC, SQLite, PostgreSQL, DuckDB y YAML, el catálogo de capacidades y `global.json`.

Consulta [instaladores y firma](/es/release/installers) para conocer los requisitos y la configuración del PATH.

## Enlazador de C++ para compilaciones nativas {#native-linker}

`vela run`, `vela test` y `vela build --mode framework-dependent` solo necesitan el SDK de .NET. Una compilación nativa (`vela build` sin modo) también necesita el enlazador de C++ de tu sistema:

| Sistema | Qué instalar |
| --- | --- |
| Windows | [Build Tools para Visual Studio](https://visualstudio.microsoft.com/downloads/) o cualquier edición de Visual Studio, con la carga de trabajo **Desarrollo para el escritorio con C++** |
| Debian y Ubuntu | `sudo apt-get install clang` |
| Fedora y RHEL | `sudo dnf install clang` |
| Alpine | `sudo apk add clang build-base` |
| macOS | `xcode-select --install` |

En Windows puedes instalarlo desde una terminal de administrador:

```powershell
winget install -e --id Microsoft.VisualStudio.BuildTools --override "--passive --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"
```

Para compilar para `win-arm64`, añade también el componente **MSVC Build Tools for ARM64**. No necesitas una terminal de desarrollador: Vela encuentra Visual Studio por sí mismo. `vela doctor` muestra el enlazador y falla cuando no hay ninguno.

## Requisitos para compilar desde el código fuente {#prerequisites-for-building-from-source}

- SDK de .NET compatible con `global.json`, que fija 10.0.201 con avance permitido a una banda de características posterior de .NET 10.
- El [enlazador de C++](#native-linker) de tu sistema.
