---
title: "De una CLI a un paquete probado"
description: "Pasa argumentos, carga configuración, registra eventos, consume una biblioteca nativa y verifica un registro local."
---

# De una CLI a un paquete probado

Conserva la [estructura del repositorio 0.13.0](./#setup). Los manifiestos usan rutas relativas a `packages/`. Si copias solo `main.vela` faltarán las dependencias.

## Leer argumentos y registrar una petición {#cli}

~~~sh
vela run examples/packages/vela-cli-app -- --help
vela run examples/packages/vela-cli-app -- --name Ada --json
~~~

::: code-group

<<< @/../examples/packages/vela-cli-app/vela.toml [vela.toml]

<<< @/../examples/packages/vela-cli-app/src/main.vela [main.vela]

:::

El separador `--` pasa los argumentos restantes a la aplicación. Busca `"logger":"greet"` y `"name":"Ada"` en la misma línea JSON. La hora varía. Omite `--name Ada` para usar el nombre predeterminado, `Vela`. Prueba `--name` sin valor para recorrer la rama de error.

## Comprobar la configuración y filtrar registros {#config}

~~~sh
vela run examples/packages/vela-std-app
vela run examples/packages/vela-logging-app
~~~

::: code-group

<<< @/../examples/packages/vela-std-app/vela.toml [std.toml]

<<< @/../examples/packages/vela-std-app/src/main.vela [config.vela]

<<< @/../examples/packages/vela-logging-app/vela.toml [logging.toml]

<<< @/../examples/packages/vela-logging-app/src/main.vela [log.vela]

:::

Las etiquetas distinguen las pestañas. Conserva los nombres `vela.toml` y `src/main.vela` en cada paquete. El primer programa verifica `retries = 3` e imprime el directorio actual. El segundo añade un campo de trabajo, emite una advertencia de ejemplo y registra `"result":"ok"`. La [consulta del runtime](./files-and-processes#process) combina ambos estilos con limpieza de archivos.

## Consumir y distribuir bibliotecas {#packages}

Este par usa una biblioteca nativa. Instala las [herramientas nativas](../guides/targets) de tu equipo y usa `build`. En Windows x64 ejecuta los comandos en una consola de desarrollador de Visual Studio.

~~~powershell
vela build examples/packages/vela-app --output artifacts/math
& ./artifacts/math/main.exe
~~~

::: code-group

<<< @/../examples/packages/vela-math/vela.toml [vela-math/vela.toml]

<<< @/../examples/packages/vela-math/src/lib.vela [lib.vela]

<<< @/../examples/packages/vela-app/vela.toml [vela-app/vela.toml]

<<< @/../examples/packages/vela-app/src/main.vela [main.vela]

:::

El consumidor comprueba la etiqueta e imprime `42`. Conserva la biblioteca junto al ejecutable. Usar `vela run` directamente en este consumidor produce `VEL9000`. Para una referencia .NET, sigue el [ejemplo de NuGet](./native-targets#managed).

### Restaurar una biblioteca local de código fuente {#registry}

Usa una copia nueva del repositorio y PowerShell 7. Este ejercicio reemplaza `examples/registry-dogfood/registry-data`. El script usa el proyecto de pruebas para empaquetar `dogfood.lib` y generar metadatos locales firmados con una clave desechable. Este ejercicio requiere el SDK de .NET.

::: code-group

<<< @/../examples/registry-dogfood/package/vela.toml [vela.toml]

<<< @/../examples/registry-dogfood/package/src/lib.vela [lib.vela]

:::

~~~powershell
pwsh -NoProfile -File examples/registry-dogfood/pack-registry.ps1
$folder = (Resolve-Path examples/registry-dogfood/registry-data).Path
$source = ([Uri]::new($folder)).AbsoluteUri
vela package restore dogfood.lib --version 0.1.0 --source $source --trusted-root "$folder/tuf/root.json"
~~~

Usa la raíz generada solo para este ejercicio local. Para un registro remoto, obtén su raíz inicial mediante un canal de confianza independiente. Consulta el [ciclo de paquetes](./package-flow) para añadir y actualizar referencias y la [seguridad del registro](../registry-security) para rotar claves.

## Verificar, inspeccionar y medir {#checks}

Combina el [inventario](../overview/modulos) y la [API de tareas](../overview/tareas). El workspace ejecuta cada miembro desde su propio directorio.

~~~sh
vela workspace check examples/packages
vela workspace test examples/packages
vela fmt examples/packages/stock --check
vela vet examples/packages/stock --deny-warnings
vela test examples/packages/stock --coverage
vela doc examples/packages/stock --output inventory.md
vela bench examples/integration/arithmetic.vela
vela profile examples/integration/arithmetic.vela
~~~

Todos los miembros del workspace deben terminar sin fallos, con dos pruebas de inventario y tres de la API. La cobertura del inventario mide las sentencias ejecutadas. El rendimiento y el perfil varían según el equipo. Ejecuta `vela test examples/packages/stock --watch` en una terminal dedicada y detenlo con Ctrl+C.

Para probar el editor, abre el inventario en un cliente LSP configurado con `vela-lsp --stdio`. Navega desde `stock.reserve` hasta su definición y previsualiza un cambio de nombre entre archivos. Continúa con [puntos de interrupción e inspección](./debug-session), [filtros de pruebas](../guides/testing) y la [referencia de la CLI](../reference/cli).
