---
title: "Referencia de la CLI"
description: "Consulta los comandos, opciones, códigos de salida, registros y herramientas del editor."
---

# Referencia de la CLI

Consulta los [destinos de aplicaciones y firmware](/es/overview/platforms) para probar escritorio, navegador, Android, Multiboot y ATmega2560 con la CLI local.

~~~text
vela new console|api|library|gui|package|app|kernel|realtime <name>
vela build <file-or-package> --target desktop|web|android|kernel-x86|realtime-x86|realtime-avr
~~~

Consulta las [novedades de 0.7.0](/es/overview/next#build) para probar el compilador local. Usa los ejemplos de la etiqueta `v0.7.0`.

Para medir los resultados, consulta los [ejemplos de desarrollo y sus límites](/es/overview/development#metrics).

Consulta [préstamos y destinos](/es/overview/next#loans) y [compatibilidad](/es/language/specification#wire) antes de distribuir una biblioteca.

~~~text
vela ir file.vela --target hir|mir
vela ir file.vela --target bitcode|llvm --output directory
vela portable file.vela --target shared --output directory
vela abi-check baseline.velaabi.json candidate.velaabi.json
vela nuget-lock package --target rid --mode native-aot
~~~

`ir --target llvm` genera el módulo de la aplicación mediante AOT de WebAssembly y requiere Clang. `portable --target llvm` genera LLVM autónomo para el subconjunto portable. El bloqueo AOT se guarda como `vela.nuget.<rid>.aot.lock.json`, separado del bloqueo administrado.

La [guía de la versión 0.6.0](/es/overview/release-06) detalla los comandos y sus requisitos.

~~~text
vela --version
vela nuget-lock [package] [--target rid]
vela bench [file.vela | package] [--check]
vela profile [file.vela | package] [-- arguments...]
vela portable file.vela --target llvm|object|native|wasm32|wasi [--output directory]
~~~

::: info Vela 0.7.0
Usa `vela doctor` para verificar el runtime. Ejecuta `vela workspace check examples/packages` y `vela workspace test examples/packages` desde la [copia de los ejemplos](../examples/#setup). Consulta la [secuencia de comandos probada](../examples/project-tools#checks).
:::

```text
vela check <file|package>
vela run <file|package> [-- program args]
vela test <file|package|directory> [--filter text] [--coverage]
vela fmt [file|directory] [--check] [--write]
vela vet <file|package> [--deny-warnings]
vela repl
vela doc [file|directory] [--output directory | file.md]
vela build <file|package> [--output dir] [--target rid] [--mode native-aot|single-file|framework-dependent]
vela targets
vela clean
vela new <console|api|library|gui|package> <name> [--output dir]
vela watch [file|package] [--test]
vela package pack [package-directory] [--version semver] [--output dir]
vela package login [--source url] [--api-key key]
vela package push <archive.vpkg> [--source url] [--api-key key]
vela package logout [--source url]
vela package restore <name> [--version range] [--source url] [--trusted-root root.json | --allow-unsigned]
vela package search [query] [--source url]
vela package add <name>[@range] [package-directory] [--source url]
vela package remove <name> [package-directory]
vela package update [package-directory] | <name> --version range [--source url]
vela package outdated [package-directory] [--source url]
```

Las opciones comunes permiten configurar el color con `--color auto|always|never`, aumentar el detalle o reducir la salida con `--quiet`.

`run` y `build` guardan un espacio de trabajo por programa y destino en la carpeta temporal `vela`. Después de la versión 0.7.0, Linux y macOS usan `~/.vela/build`, que solo puede abrir el usuario actual. La cuenta de administrador usa `/var/cache/vela/build` en Linux. Con `VELA_BUILD_DIR`, Vela usa la carpeta `vela-build` dentro del directorio que elijas. Vela crea ese directorio si hace falta y rechaza uno en el que cualquier cuenta pueda escribir. Elige uno cuyo propietario y grupo sean de confianza, porque Vela ejecuta los programas guardados ahí. Si el código generado, el proyecto, `global.json`, el runtime vinculado y los artefactos permanecen iguales, se omite el SDK. `vela clean` borra la caché. Después de la versión 0.7.0, los paquetes grandes guardan también ahí el [código generado de las funciones sin cambios](../overview/development#body-cache). `run` transmite la salida en directo, reenvía la entrada estándar y utiliza el directorio actual. Ctrl+C cancela el comando y sus procesos dependientes y devuelve 130.

Vela 0.7.0 admite Native AOT para SQLite. Las aplicaciones HTTP usan el framework por defecto. Para [publicar el servidor nativo](/es/overview/development#aot) usa `--mode native-aot`. En 0.7.0 el modo AOT explícito genera código nativo o informa del error. Consulta los [adaptadores probados](/es/overview/next#adapters). `--target` acepta identificadores de .NET y los alias `windows`, `linux`, `macos`, `wasm`, `wasm32` y `wasi`. `vela targets` muestra los destinos y la disponibilidad de AOT desde el equipo actual. Usa un equipo del sistema operativo de destino para AOT o elige un modo portátil. Para archivos individuales sin modo de publicación, `--target wasm32` y `--target wasi` usan [Clang por defecto](/es/overview/release-06#wasm). Consulta las [herramientas para navegador y WASI](/es/overview/next#targets).

`--check` y `--write` pertenecen a `fmt`. `--filter` y `--coverage` se aplican a `test`. `--deny-warnings` se reserva para `vet`. `--trusted-root` y `--allow-unsigned` solo se admiten en `package restore` y son mutuamente excluyentes. La CLI rechaza usos incompatibles al analizar los argumentos.

## Plantillas y vigilancia {#scaffolding-and-watch}
`vela new <plantilla> <nombre>` crea un proyecto sin dependencias con `vela.toml`, un archivo en `src/`, README y `.gitignore`. Admite `console`, `api`, `library`, `gui`, `package`, `app`, `kernel` y `realtime`. `--output` selecciona la carpeta superior. Se rechazan destinos con contenido.

`vela watch [archivo|paquete]` ejecuta `check` y lo repite al cambiar un archivo `.vela` o `vela.toml`. Agrupa notificaciones y omite `bin/`, `obj/`, `.vela/`, artefactos y cambios del archivo de bloqueo. Con `vela watch --test` repite las pruebas. Ctrl+C devuelve 130.

## Pruebas {#tests}
`vela test` compila un ejecutor que invoca en orden de declaración las funciones de nivel superior con `@test`. No ejecuta `main` ni instrucciones de script. Cada prueba carece de parámetros y genéricos, devuelve `Void` y admite `async fn`. Falla si una aserción no se cumple o se propaga un error de ejecución.

```text
running 2 tests
test suma_funciona ... ok (0.23 ms)
test suma_negativos ... FAILED (0.06 ms)

failures:
  suma_negativos (suma.vela:15:4)
    assertion failed: suma(-2, -3) == -4 (at suma.vela:16:5)

test result: FAILED. 1 passed; 1 failed; 0 filtered out; finished in 0.97 ms
```

- La ubicación muestra la ruta resuelta por la CLI. El ejemplo la abrevia.
- `--filter texto` selecciona nombres que contienen el texto sin distinguir mayúsculas. El resto se cuenta como filtrado.
- El código de salida es 0 si todas las seleccionadas pasan y 1 si falla alguna.
- Se ejecutan las pruebas del paquete raíz y se excluyen las dependencias.
- `--coverage` instrumenta el ejecutor, informa por archivo y línea y escribe `coverage/coverage.json` o la salida indicada en `--output`. Mantiene el código de salida.
- Las pruebas tienen su propia caché. Alternar con `vela run` no obliga a reconstruir ambos programas.
- `VEL3038` indica firma inválida o uso en `main`. `VEL3026` señala argumentos de `@test` o ubicación indebida del atributo. `VELW007` avisa si faltan pruebas.

En un directorio sin `vela.toml`, el comando descubre programas `*_test.vela`. Cada archivo se compila como programa ordinario y aprueba si sale con código 0. Basta usar `assert`. El resumen separa los errores de compilación y el comando devuelve 1 si algún archivo falla.

## Formato {#formatting}
`vela fmt` procesa un archivo o todos los archivos `.vela` de un directorio. Por defecto recorre el directorio actual y omite `bin`, `obj`, `artifacts`, `node_modules` y carpetas ocultas. Aplica cuatro espacios por nivel y normaliza espacios, conservando comentarios y saltos de línea del autor.

En líneas de más de 100 caracteres busca la lista exterior `(...)` o `[...]` que contenga comas. Coloca un elemento por línea y el cierre en otra línea. Repite este criterio para listas anidadas largas. Las líneas sin listas divisibles pueden superar el límite. Reduce varias líneas vacías a una y elimina las contiguas a delimitadores de apertura o cierre. Conserva el final de línea predominante y la marca BOM UTF-8 si existe. Termina con un único salto y repetir la operación produce el mismo resultado.

Un archivo con errores de sintaxis se conserva y genera `VEL9002` y salida 1. La escritura es predeterminada y se puede indicar con `--write`. En CI usa `--check` para listar los archivos pendientes sin escribir y devolver 1 con `VEL9003`. Las opciones son excluyentes.

```text
vela fmt src --check
```

## Análisis estático y consola interactiva {#linting-and-the-repl}
`vela vet <archivo|paquete>` compila y revisa el árbol sintáctico. Muestra advertencias de estilo y corrección. Devuelve 0 sin hallazgos y permite exigir salida 1 ante advertencias con `--deny-warnings`.

`vela repl` agrega cada entrada al código de sesión, recompila el conjunto y lo ejecuta. Conserva las declaraciones aceptadas y revierte las entradas con errores. Las llaves abiertas continúan con el indicador `....`. Admite `:help`, `:show` para ver el código, `:reset`, `:quit` y `:exit`. El fin de la entrada también cierra la sesión.

## Documentación {#documentation}
`vela doc` convierte comentarios validados `///` y `/** */` en Markdown. Acepta un archivo o un directorio recursivo. Por defecto escribe una página por archivo e `index.md` en `docs/api`. `--output` permite otro destino o un archivo combinado si termina en `.md`. Convierte `@param`, `@returns` y `@throws` en secciones, copia las firmas y omite `@doc(hidden)`. Los errores de análisis producen salida 1.

## Publicación en galería {#package-publishing}

- **pack** lee `vela.toml`, comprueba SemVer 2.0 con versiones preliminares y escribe `<nombre>.<versión>.vpkg` en `artifacts/` o `--output`. El archivo contiene `vpkg.json` con nombre, versión, clase y SHA-256 por archivo. Las marcas temporales fijas permiten reproducir el contenido.
- **login** guarda la clave del origen en `~/.vela/credentials.json`. La obtiene de `--api-key`, `VELA_API_KEY` o un diálogo oculto. Linux y macOS restringen el archivo al propietario.
- **push** envía un archivo `.vpkg`. Un origen terminado en `.json` se trata como índice de servicios tipo NuGet. El arreglo `resources` debe contener `PackagePublish` y su `@id` indica el destino. Las demás URL se usan directamente. La clave viaja en `X-Vela-ApiKey`. Se distinguen los errores 401 y 403, 409 por duplicado y 413 por tamaño.
- **logout** elimina la credencial del origen.

El origen predeterminado es `https://packages.vela.dev/v3/index.json`.

## Registros de bibliotecas de código fuente {#source-library-registries}
Los registros `.vlpkg` locales o alojados en un servidor propio tienen un protocolo separado de la galería `.vpkg`.

- **search** consulta `/search` o recorre un registro local y muestra la última versión y todas las publicadas. Sus resultados sirven para descubrir paquetes.
- **add** restaura la versión más reciente del intervalo en caché, comprueba los metadatos TUF cuando corresponda y escribe `name = { version = "...", source = "..." }` en `vela.toml`. Actualiza `vela.lock` con el esquema portátil v2. `VELA_CACHE_DIR` cambia el destino de caché.
- **remove** quita la declaración y actualiza el bloqueo, manteniendo la copia de caché para otros proyectos.
- **update** elige la versión más reciente permitida por cada intervalo. Puedes cambiar el intervalo de una dependencia con `--version`.
- **outdated** compara los intervalos declarados, la versión en caché, la última permitida y la última publicada.

El registro propio requiere `Registry:ApiKey` para publicar. Las versiones son inmutables. Windows protege las credenciales con DPAPI. Fuera de la interfaz local se exige HTTPS.
### Restauración y confianza {#restore-and-trust}
`restore` utiliza el protocolo de archivos o HTTP de `.vlpkg`. Por defecto usa el directorio local `registry`. Para un registro firmado, obtén la raíz de confianza por un canal autenticado independiente.

```sh
vela package restore acme.math --version '^1.0.0' --source https://registry.example/ --trusted-root ./trusted-root.json
```

La raíz aceptada se fija por origen en `~/.vela/trust`. Puedes cambiar la ubicación con `VELA_TRUST_DIR` o suministrar la raíz con `VELA_TUF_ROOT`. Después puedes omitir `--trusted-root`. Las rotaciones se comprueban paso a paso, se rechazan retrocesos y se verifican de nuevo los archivos en caché. Si borras los registros de confianza, debes proporcionar otra vez la raíz actual.

La confianza en el primer uso requiere `VELA_TRUST_ON_FIRST_USE=1` y, si es HTTP sin cifrar fuera del equipo, también `VELA_ALLOW_INSECURE_TOFU=1`. En un registro de desarrollo sin firma puedes usar `--allow-unsigned` o `VELA_ALLOW_UNSIGNED=1`. Es incompatible con `--trusted-root` y no permite rebajar la confianza de un origen conocido ni aceptar metadatos TUF parciales o mal formados.

## Integración con editores {#editor-support}
Los instaladores, archivos portátiles y scripts `eng/install-local.ps1` y `eng/install-local.sh` colocan `vela-lsp` junto a `vela` en el PATH. Para archivos `.vela` configura `vela-lsp --stdio`. Para diagnósticos JSON usa `vela-lsp --check-file <ruta>`.

- **Información al pasar el cursor** con declaración, tipo y comentario `///`.
- **Navegación** a definiciones, referencias y resaltado en el documento.
- **Completado** de miembros después de `.`, incluido `self.`, o de palabras clave y símbolos visibles.
- **Renombrado** de declaraciones y usos, incluidos argumentos con nombre como `Point(x: 1)`. Rechaza palabras reservadas, nombres integrados, identificadores inválidos y documentos con errores sintácticos.
- **Símbolos del documento** para el esquema del editor y **ayuda de firmas** con el parámetro activo.
- **Acciones rápidas** para `VEL3008`, `VELW005` y `VELW006` y formato del documento.
- **Pistas de tipo** para variables locales sin anotación y **tokens semánticos** con formato de `vela fmt`.

Las posiciones usan UTF-16. Cada versión del documento se compila una vez para diagnósticos y solicitudes. Durante un error de sintaxis, la navegación y el completado conservan el último análisis válido.

`vela-dap --stdio` admite `program`, `args`, `cwd`, `stopOnEntry` y `velaPath`. Ejecuta `vela run` con puntos de control para pausas, pasos, continuación y pila. Durante la pausa muestra variables, colecciones, tuplas, registros, `Option` y `Result`. Evalúa literales y rutas como `user.scores[1]` en modo de solo lectura. Consulta la [guía de depuración](/es/guides/debugging).
