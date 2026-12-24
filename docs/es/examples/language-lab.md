---
title: "Funciones, tipos y errores"
description: "Ejecuta programas completos y observa lo que ocurre al compilar, al ejecutar y al liberar recursos."
---

# Funciones, tipos y errores

Usa los [ejemplos de 0.12.0](./#setup) desde la raíz del repositorio. Cada pestaña contiene un archivo distinto. Ejecuta los comandos de uno en uno y compara la salida que aparece después de los mensajes del compilador.

## Interpretar el valor devuelto {#control}

~~~sh
vela run examples/hello.vela
vela run examples/void-functions.vela
vela run examples/control-flow.vela
vela run examples/factorial.vela
~~~

::: code-group

<<< @/../examples/hello.vela [hello.vela]

<<< @/../examples/void-functions.vela [void-functions.vela]

<<< @/../examples/control-flow.vela [control-flow.vela]

<<< @/../examples/factorial.vela [factorial.vela]

:::

Los dos saludos imprimen `Hello, Vela!`. El bucle imprime `loop completed with expected total` seguido de `25`. El programa recursivo calcula `10!` e imprime `3628800`. Cambia el argumento a `0` para probar el caso base.

## Pasar datos a funciones {#arguments}

~~~sh
vela run examples/named-default-arguments.vela
vela run examples/lambda-capture.vela
vela run examples/generics.vela
vela run examples/destructuring.vela
~~~

::: code-group

<<< @/../examples/named-default-arguments.vela [named-default-arguments.vela]

<<< @/../examples/lambda-capture.vela [lambda-capture.vela]

<<< @/../examples/generics.vela [generics.vela]

<<< @/../examples/destructuring.vela [destructuring.vela]

:::

- Compara `14`, `19` y `22` para distinguir los argumentos que toman su valor predeterminado. La clausura imprime `Hello Vela` y la función genérica imprime `7`.
- La desestructuración produce `api`, `8`, `localhost` y `8080` en líneas separadas. Cambia los valores de entrada y observa qué variables cambian.

## Elegir una representación {#types}

~~~sh
vela run examples/primary-constructors.vela
vela run examples/types-objects.vela
vela run examples/multiple-interfaces.vela
vela test examples/integration/record-methods.vela
~~~

::: code-group

<<< @/../examples/primary-constructors.vela [primary-constructors.vela]

<<< @/../examples/types-objects.vela [types-objects.vela]

<<< @/../examples/multiple-interfaces.vela [multiple-interfaces.vela]

<<< @/../examples/integration/record-methods.vela [record-methods.vela]

:::

El primer programa imprime `Ada` y `125`. El contador empieza con `4` y `Counter`. Las llamadas a través de dos interfaces producen `requests`, `42` y `0`. La prueba del registro comprueba que cuatro artículos a tres unidades de coste sumen `12`.

En una copia cambia `item.total()` por `item.price()`. El compilador informa de `VEL3043` porque `price` es privado. Consulta [la visibilidad entre archivos](../overview/support#modules) para probarlo en un paquete.

## Distinguir un valor ausente de un error {#results}

~~~sh
vela run examples/match-option-result.vela
vela run examples/contracts.vela
vela run examples/language-foundations.vela
vela run examples/managed-resources.vela
~~~

::: code-group

<<< @/../examples/match-option-result.vela [match-option-result.vela]

<<< @/../examples/contracts.vela [contracts.vela]

<<< @/../examples/language-foundations.vela [language-foundations.vela]

<<< @/../examples/managed-resources.vela [managed-resources.vela]

:::

`Option` representa la ausencia de un valor y `Result` conserva el motivo del error. El primer programa recorre las cuatro ramas e imprime `21`, `missing`, `42` y `error: not available`. La división imprime `7`. En una copia cambia `divide(42, 6)` por `divide(42, 0)` para activar la aserción antes de dividir.

El ejemplo asíncrono imprime `42`, luego `finally` y al final `deferred cleanup`. Compara la lista administrada con [la propiedad explícita de un flujo](./native-targets#ownership) y el [procesamiento con canales](./concurrent-pipeline).

## Interpretar un diagnóstico {#diagnostics}

~~~sh
vela run examples/attributes.vela
vela doc examples/attributes.vela --output attributes.md
vela check examples/diagnostics.vela
~~~

::: code-group

<<< @/../examples/attributes.vela [attributes.vela]

<<< @/../examples/diagnostics.vela [diagnostics.vela]

:::

El primer programa imprime `running build` y `0.2.0`. Revisa las declaraciones visibles en la documentación. El último comando **debe fallar** con `VEL3004` al reasignar `answer`. Usa `var` si el valor debe cambiar e imprímelo para resolver `VELW005`. [Referencia de diagnósticos](../language/diagnostics).
