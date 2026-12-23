---
title: "Bibliotecas nativas, LLVM y WebAssembly"
description: "Llama a Vela desde C y C++, ejecuta el subconjunto portable en WebAssembly y compáralo con una aplicación administrada que usa NuGet."
---

# Bibliotecas nativas, LLVM y WebAssembly

Empieza en la [raíz del repositorio](./#setup). Estos ejemplos de PowerShell usan una consola de desarrollador de Windows x64 con Clang, Clang++ y un enlazador nativo. Añade las herramientas al `PATH`. Para Wasm añade `wasm-ld` y Node.js.

## Exportar un cálculo a C++ {#cpp}

::: code-group

<<< @/../examples/integration/arithmetic.vela [arithmetic.vela]

<<< @/../examples/integration/arithmetic.cpp [arithmetic.cpp]

:::

~~~powershell
$source = 'examples/integration/arithmetic.vela'
vela portable $source --target llvm --output artifacts/llvm
vela portable $source --target object --output artifacts/math
clang++ -std=c++17 -Iartifacts/math examples/integration/arithmetic.cpp artifacts/math/arithmetic.obj -o artifacts/math/caller.exe
& ./artifacts/math/caller.exe
~~~

Busca `vela_total` en la salida LLVM y la cabecera generada. El consumidor pasa `10`, `4` y `3` e imprime `37`. También comprueba que `vela_main()` devuelva cero. En Linux usa `.o` y una ruta de ejecutable propia de esa plataforma.

## Devolver registros anidados y gestionar un callback {#callback}

~~~powershell
$control = 'examples/integration/portable-control.vela'
$out = 'artifacts/obj'
vela portable $control --target object --output $out
clang -std=c17 "-I$out" examples/integration/portable-control.c "$out/portable-control.obj" -o "$out/control.exe"
& "./$out/control.exe"
~~~

::: code-group

<<< @/../examples/integration/portable-control.vela [portable-control.vela]

<<< @/../examples/integration/portable-control.c [portable-control.c]

:::

Lee `invoice` junto a `VelaInvoke_invoice`. El cliente C aporta la función de retorno y su contexto. Comprueba 10 000 llamadas, una liberación y el rechazo de una invocación posterior. Espera la línea de éxito que empieza por `C ABI passed`. Usa la cabecera generada para conocer la disposición exacta de los tipos.

## Intercambiar registros con un callback desde varios hilos {#callback-records}

::: info Después de Vela 0.7.0
En la versión 0.7.0 un callback solo usa números y `Bool`, y un enlace solo admite llamadas de un hilo a la vez.
:::

Una tienda conoce sus precios y sus existencias. Vela decide el descuento y el total. El callback recibe un `Line` y devuelve un `Offer`, ambos como estructuras completas de C.

~~~powershell
$tienda = 'examples/integration/callbacks.vela'
vela portable $tienda --target object --output $out
clang -std=c17 "-I$out" examples/integration/callbacks.c "$out/callbacks.obj" -o "$out/tienda.exe"
& "./$out/tienda.exe"
~~~

::: code-group

<<< @/../examples/integration/callbacks.vela [callbacks.vela]

<<< @/../examples/integration/callbacks.c [callbacks.c]

:::

Espera `800000 calls from 8 threads used records in both directions.` En Linux usa `.o` y añade `-pthread`. El programa también intenta liberar un enlace desde su propio callback, que devuelve `false`, y lo libera una vez cuando no hay ninguna llamada en curso.

Respeta estas reglas en tu cliente:

- Guarda con `let` el registro que devuelve un callback antes de leer un campo, como hace `let offer = ask(line, discount);`.
- Los hilos comparten el contexto. Protégelo si un callback lo modifica.
- Da a cada hilo su propio enlace cuando las llamadas son cortas. Ocho hilos hicieron 40 millones de llamadas por segundo con un enlace y unos 580 millones con ocho. El equipo tenía 24 procesadores lógicos y usaba Linux.

Para bibliotecas con `public ffi fn`, compara la [compilación y el consumo de una biblioteca compartida](./native-library) con la [liberación de búferes y las actualizaciones binarias](../overview/next#ffi). `vela abi-check` compara dos manifiestos. Una firma compatible no garantiza el mismo comportamiento.

## Ejecutar un módulo Wasm y un comando WASI {#portable}

~~~powershell
$control = 'examples/integration/portable-control.vela'
vela portable $control --target wasm32 --output artifacts/wasm
vela portable $control --target wasi --output artifacts/wasi
node eng/tests/portable-control.mjs artifacts/wasm/portable-control.wasm artifacts/wasi/portable-control.wasm
~~~

La [prueba de Node](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.7.0/eng/tests/portable-control.mjs) llama a las exportaciones del módulo, inspecciona la memoria y ejecuta el comando WASI. También comprueba punteros de salida inválidos y límites aritméticos. Para una aplicación visible con controles, compila [el inventario con `--target web`](../overview/platforms#web).

## Usar NuGet y el runtime administrado del navegador {#managed}

::: code-group

<<< @/../examples/integration/managed/vela.toml [vela.toml]

<<< @/../examples/integration/managed/src/main.vela [main.vela]

:::

~~~powershell
$pkg = 'examples/integration/managed'
vela test $pkg
vela run $pkg
~~~

El ejemplo fija la versión de `Humanizer.Core` e invoca una sobrecarga estática con dos argumentos. `EnglishPlural` comprueba que `task` se convierte en `tasks`. Conserva los archivos de bloqueo incluidos. Con las herramientas WebAssembly de .NET y Node.js instaladas, publica el mismo paquete para el navegador.

~~~powershell
vela publish examples/integration/managed --target browser-wasm --output artifacts/browser
node artifacts/browser/vela-main.js
~~~

Espera de nuevo `tasks`. La compilación administrada distribuye un runtime. El backend portable admite un subconjunto menor del lenguaje. Al cambiar versiones de dependencias, revisa los cambios de `nuget-lock` para cada destino. Consulta los [requisitos de AOT y adaptadores](../overview/next#adapters).

## Inspeccionar la propiedad y las representaciones del compilador {#ownership}

~~~sh
vela vet examples/integration/resources.vela --deny-warnings
vela run examples/integration/loans.vela
vela run examples/integration/ownership.vela
vela ir examples/integration/loans.vela --target hir
vela ir examples/integration/loans.vela --target mir
~~~

::: code-group

<<< @/../examples/integration/resources.vela [resources.vela]

<<< @/../examples/integration/loans.vela [loans.vela]

<<< @/../examples/integration/ownership.vela [ownership.vela]

:::

El flujo se transfiere a `owner`. Un préstamo mutable escribe cuatro bytes y termina antes de los dos préstamos compartidos. Cuando ambos lectores salen de su ámbito, el propietario imprime `Vela`. Busca `cleanup=True` y `Branch` en MIR. Compara el inventario con los [límites del análisis de tiempos de vida](../overview/next#loans).
