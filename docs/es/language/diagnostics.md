---
title: "Diagnósticos y seguridad"
description: "Identifica errores de compilación y ejecución mediante su código y ubicación."
---

# Diagnósticos y seguridad

La CLI muestra las etapas con color. En scripts puedes usar `--quiet` o `--color never`.

Las comprobaciones del runtime convierten desbordamientos, divisiones por cero, nulos, índices, claves ausentes, conversiones inválidas y cancelaciones en excepciones con ubicación. Los errores aritméticos señalan el operador.

`VEL3002` indica tipos incompatibles o un operador fuera de la restricción genérica. Por ejemplo, `+` requiere `Numeric` y `<` requiere `Comparable` o `Numeric`. `VEL3010` indica una restricción desconocida. `VEL3030` señala lambdas con más de 16 parámetros o un parámetro `Void`.

`VELW005` y `VELW006` revisan variables y constantes locales. Se excluyen parámetros, enlaces de bucle, `catch`, patrones y nombres que comienzan por `_`.

| Código | Significado |
| --- | --- |
| `L010` | Literal numérico mal formado, separador incorrecto o sufijo entero en un real |
| `L011` | Llave `}` aislada en una cadena interpolada. Escribe `}}`. |
| `P017` | Expresión `if` sin `else` |
| `P018` | Campo de variante con valor predeterminado |
| `P019` | Más de 500 [niveles anidados](./grammar#rules). Usa una lista o un bucle. |
| `VEL3000` | Un nombre se declara dos veces, o un miembro usa un nombre que ya tienen todos los tipos, como `ToString`, o un `Equals` que cambiaría cómo se comparan sus valores |
| `VEL3006` | El compilador no puede deducir un tipo: escribe el tipo de la variable para `nil` y `[]`, o los argumentos de tipo de la llamada |
| `VEL3004` | Cambio de una constante, de un enlace `let` o de un campo que no es `var`, también dentro de una estructura guardada en ese campo |
| `VEL3023` | Los argumentos de una llamada no corresponden a los parámetros, o el valor por defecto de un parámetro se usa a sí mismo |
| `VEL3031` | Asignación compuesta usada como valor, o un cambio que solo recibiría la copia de una estructura |
| `VEL3032` | Rango fuera del encabezado `for`, límite no entero o paso cero |
| `VEL3033` | Interpolación de `Void` |
| `VEL3034` | Constante cíclica o expresión no constante en compilación |
| `VEL3035` | Rama de expresión `match` o `if` sin valor |
| `VEL3036` | Una enumeración se contiene por valor. Usa una lista o clase. |
| `VEL3037` | El argumento de tipo incumple una restricción |
| `VEL3038` | Firma de `@test` inválida o prueba sobre `main` |
| `VEL3051` | Tipo, nombre o campo que un [esquema GraphQL](../guides/graphql#types) no puede representar |
| `VEL3052` | Tipo, nombre, número o código de error que [gRPC](../guides/grpc#types) no puede representar |
| `VEL3053` | Una sentencia calcula un valor que nadie usa, o una `async fn` llama a otra sin `await` |
| `VEL3054` | Un [bucle paralelo](../guides/parallel#rules) cambia algo que comparten sus iteraciones |
| `VEL3055` | Un tipo, un valor por defecto, un texto constante o un contrato de datos necesita demasiado código. El nombre de un tipo, como `List<Int>`, puede tener 8.192 caracteres. Los valores por defecto que están unos dentro de otros pueden sumar unos 500 niveles de sintaxis. Los de las llamadas de una expresión pueden tener 134 millones de caracteres de código generado, contados una vez por cada nivel de la expresión que los contiene. Los demás límites son para todo el programa: unos 4 millones de caracteres para sus tipos largos y sus valores por defecto, 8 millones para los textos constantes que el compilador une con `+`, unos 8 millones para el código que lee y escribe tipos como JSON, YAML, GraphQL, Protobuf o filas de una base de datos, y 262.144 campos en los tipos que usan los contratos de datos y los bucles paralelos, donde un campo con un tipo largo cuenta como varios |
| `VELW004` | Expresión constante `Int` que siempre desborda o divide por cero |
| `VELW005` | Variable local o constante sin usar. Para conservarla, antepón `_`. |
| `VELW006` | Variable `var` que nunca se reasigna. Usa `let`. |
| `VELW007` | No se encontraron funciones `@test` |
| `VELW008` | Una sentencia fuera de una función no se ejecuta nunca, porque el programa tiene una función `main` |
| `VEL9001` | Comando cancelado con Ctrl+C, salida 130 |
| `VEL9002` | `vela fmt` conserva un archivo con errores de sintaxis |
| `VEL9003` | `vela fmt --check` encontró archivos pendientes de formato, salida 1 |

Consulta los [diagnósticos de módulos y contratos](/es/overview/support#modules) de la rama de desarrollo.
