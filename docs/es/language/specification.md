---
title: "Contratos del lenguaje Vela"
description: "Gramática, reglas de tipos, orden de evaluación, tiempos de vida y compatibilidad nativa del compilador en desarrollo."
lang: es-MX
---

# Contratos del lenguaje Vela

Esta especificación en desarrollo define las reglas siguientes para el código compilado desde este repositorio. “Debe” expresa un requisito de conformidad. Cada sección indica pruebas o ejemplos ejecutables. Las reglas específicas de un destino tienen prioridad sobre las generales. El [recorrido](./tour) presenta el lenguaje mediante ejemplos y los [cambios del compilador](../overview/next) distinguen lo incorporado después de 0.6.0.

## 1. Texto fuente y nombres {#source}

Los identificadores distinguen mayúsculas. La primera unidad UTF-16 debe ser una letra o `_`. Las siguientes también pueden ser dígitos. Los dígitos de los literales son ASCII. Espacios, saltos y comentarios separan tokens. Los comentarios de línea empiezan con `//` o `#`. Los comentarios de bloque `/* ... */` admiten anidamiento. Los comentarios de documentación `///` y `/** ... */` se asocian a la declaración siguiente si solo hay espacios o saltos de línea entre ambos. Las posiciones usan un inicio y un final exclusivo.

Los enteros decimales, hexadecimales (`0x`) y binarios (`0b`) permiten `_` entre dígitos. La parte fraccionaria o el exponente indican un real. Los enteros sin sufijo usan `Int` y los reales `Double`. Los sufijos `U`, `L`, `f`, `d` y `m` seleccionan `UInt`, `Long`, `Float`, `Double` y `Decimal`. Tanto `nil` como `null` representan un valor opcional vacío en un contexto admisible.

Pruebas de conformidad — casos del analizador léxico y sintáctico en `Vela.Core.Tests`.

## 2. Gramática del código fuente {#grammar}

La [gramática](./grammar) contiene todos los tokens, las producciones, la precedencia, las palabras contextuales y cómo continúa el parser después de un error. Un programa debe cumplirla. Las reglas de las secciones siguientes restringen las declaraciones permitidas en cada posición.

`try` requiere un `catch` o un `finally`. Los casos de `switch` usan valores y `match` puede enlazar los datos de una variante.

Pruebas de conformidad — `GrammarConformanceTests` compara las producciones publicadas con el compilador. `ParserRecoveryTests` comprueba los mensajes y su lugar.

## 3. Tipos, enlaces y llamadas {#types}

- No se puede reasignar un enlace `let`. Un enlace `var` permite asignaciones de tipo compatible. Una asignación con `=` también es una expresión, y su valor es el que guarda, como en `n > 0 && (x = n) > 2`. Una compuesta, como `+=`, solo es una instrucción. El compilador debe evaluar las constantes, incluidas las que no se usan. Todo enlace debe estar visible en su punto de uso. Un miembro privado solo es accesible dentro del tipo que lo declara. Las declaraciones internas pertenecen al paquete y una declaración externa debe ser pública.
- `Int` y `UInt` son enteros de 32 bits con y sin signo. `Long` tiene 64 bits con signo. `Float` y `Double` usan binary32 y binary64. `Decimal` usa el tipo decimal administrado. `Text` representa una cadena y `String` es un alias. `Void` es un tipo de retorno y `Unit` su forma antigua. `T?` representa `Option<T>`. Acceder al valor de un opcional vacío provoca un error.
- El constructor de un registro sigue el orden de los campos declarados. Una clase declara los parámetros de construcción e inicializa cada campo. Una estructura se construye a partir de sus campos. Asignar una estructura la copia. Un cambio a través de una variable, de un campo `var` o de un elemento de un `Array` o de una `List` ocurre en ese lugar, y un cambio que solo recibiría una copia es un error. Los métodos usan `self` para el receptor. Una implementación debe satisfacer sus interfaces. Las tuplas tienen de dos a ocho elementos. `registro with { campo: valor }` evalúa el registro y luego cada valor en el orden del código, y devuelve una copia con esos campos cambiados. `with` solo es una palabra clave cuando le siguen una llave, un nombre y dos puntos. Los datos de variantes se asignan por posición y `_` descarta un valor. Una variante con datos, usada sin argumentos, es la función que la construye. Un enum no debe contenerse recursivamente por valor.
- Los parámetros obligatorios preceden a los opcionales y los argumentos posicionales preceden a los nombrados. Cada argumento se evalúa una vez. El valor predeterminado se evalúa en la llamada y puede usar parámetros anteriores. Los tipos concretos deben satisfacer sus restricciones, como `Numeric`, `Equatable`, `Comparable` o una interfaz del usuario. El código genérico solo admite operaciones permitidas por esas restricciones. Las funciones, los tipos, los métodos y los métodos de interfaz pueden declarar parámetros de tipo.
- `[]` y `nil` no tienen un tipo propio. Toman el de la variable, el campo, el parámetro, el elemento o el resultado que los recibe. Se puede llamar a cualquier expresión con un tipo de función.

Ejemplos de conformidad — `examples/generics.vela`, `examples/language-foundations.vela` y `ProjectTests`.

## 4. Evaluación y flujo de control {#evaluation}

Los operadores binarios se asocian a la izquierda. Las líneas siguientes van de menor a mayor precedencia. Los unarios tienen prioridad superior. Una expresión con cortocircuito debe omitir el operando derecho si el izquierdo determina el resultado. Una expresión condicional solo evalúa la rama elegida.

~~~text
||
&&
|
^
&
== !=
< <= > >=
<< >>
+ -
* / %
~~~

Las operaciones comprobadas deben detectar desbordamiento entero, división por cero, desplazamientos inválidos y resultados aritméticos no finitos. El desplazamiento debe ser no negativo e inferior al ancho del operando izquierdo. Los índices deben pertenecer a la colección. El backend administrado produce excepciones de ejecución y LLVM portable genera una trampa al fallar una comprobación.

Los límites y el paso de un rango se evalúan una vez. `..` excluye el extremo y `..=` lo incluye si se alcanza. El paso predeterminado es uno. Un paso cero es inválido y uno negativo recorre en sentido descendente. Salir del dominio con signo termina la iteración. `continue` avanza el bucle más cercano y `break` sale de él. Un match debe cubrir cada variante o incluir una alternativa predeterminada. Un caso de switch no continúa al siguiente.

Ejemplos de conformidad — `examples/integration/portable-control.vela` y `eng/tests/portable-control.mjs`.

## 5. Excepciones, tareas y tiempos de vida {#resources}

Una llamada asíncrona produce `Future<T>` y solo una función asíncrona puede esperarla. La cancelación es explícita. `defer` captura el receptor y los argumentos al registrarse. El bloque debe ejecutar las acciones en orden inverso al salir normalmente, retornar, interrumpir o continuar un bucle, o propagar una excepción. El manejador específico debe preceder al más general que cubra la misma excepción. El finalizador se ejecuta al abandonar la construcción protegida.

Todo fallo que un programa puede controlar deriva de `VelaRuntimeException` y expone `message` y `source_location`. Un `assert` que no se cumple lanza `VelaAssertionException`. Un motor SQL lanza `VelaDatabaseException`, que también expone `kind` y `code`. La clase es `unique`, `foreign_key`, `not_null`, `check`, `busy`, `unavailable`, `syntax` u `other`, y no depende del motor. Una operación de un módulo principal no debe lanzar otra excepción por un fallo esperado. Los [fallos de cada módulo](../guides/failures#types) forman parte de este contrato.

Cuando ningún manejador recibe un fallo, el programa ejecuta las acciones registradas y los finalizadores, escribe en la salida de errores una línea que empieza por `error:` y termina con el código 1. La línea contiene el mensaje y la ubicación. Con `VELA_BACKTRACE=1` le sigue la traza de .NET. Una función exportada de una biblioteca compartida que [tiene un estado](../guides/native-interop#failures) lo devuelve en su lugar.

En funciones con transferencias explícitas de streams, un propietario local procede de `memory`, `open_read`, `create` o `move` en un `let` directo. Un propietario movido o cerrado queda inutilizable. Si su cierre está diferido no se puede mover. Un préstamo mutable excluye otros préstamos y el uso del propietario. Los préstamos compartidos permiten consultar la longitud. Terminan al salir del bloque y no pueden devolverse ni capturarse. Si alguna rama puede mover el propietario, este queda invalidado en la unión. Un bucle no puede consumir un propietario externo. Las infracciones producen `VEL3048`. Véase `CompilerContractTests`.

Un préstamo puede pasar como argumento posicional a una función síncrona de Vela con parámetro `ByteStream` y sin genéricos. La llamada debe aportar todos los argumentos. Un préstamo exclusivo puede ocupar una sola posición. El análisis usa el destino resuelto y propaga los permisos de lectura a través de las llamadas, incluidas las recursivas. Una función que recibe el préstamo no puede cerrarlo, devolverlo, almacenarlo ni transferir su propiedad.

## 6. Paquetes, ejecución y compatibilidad binaria {#abi}

Las importaciones explícitas se resuelven antes de los cuerpos de las funciones. El alias predeterminado es el segmento final. El punto de entrada `main` no recibe parámetros ni tipos genéricos. Usa `Int` para devolver un estado o `Void` para terminar con éxito. Sin tipo de retorno, devuelve `Void`. Las sentencias fuera de una función forman un script y solo se ejecutan cuando no hay `main` (`VELW008`). El modo de pruebas invoca funciones `@test` sin parámetros ni argumentos genéricos y con retorno `Void`. Pueden ser asíncronas. Los errores del compilador impiden generar artefactos.

Un nombre de tipo o constante sin calificar designa la declaración de su propio módulo. Si no existe, designa una declaración accesible de un módulo importado y, después, una de un archivo sin módulo. Dos importaciones accesibles con el mismo nombre son un error (`VEL3050`). En `alias.Nombre`, el alias selecciona el módulo. Los nombres de los tipos integrados conservan su significado salvo en un módulo que declare un tipo con ese nombre. Un patrón de enum se refiere al tipo del valor comparado. Ejemplos de conformidad — `TypeNamespaceTests` y `examples/packages/orders`.

La cabecera C generada define cada firma exportada. La biblioteca compartida usa Cdecl. El texto de entrada se presta como puntero UTF-8 y número de bytes. Los resultados en búfer de las ABI v2 y v3 contienen puntero, longitud, capacidad e identificador de asignador. La longitud no debe superar la capacidad. El cliente debe liberar cada resultado propio mediante la misma biblioteca exactamente una vez. Usa `vela_buffer_drop` para limpiar el descriptor. La ABI v3 incluye arreglos y opciones de escalares admitidos. Una sustitución debe conservar identidad del paquete, nombre de biblioteca, destino, protocolo, símbolos existentes, orden de parámetros y tipos de retorno. Consulta la [prueba ejecutable de compatibilidad](../overview/next#ffi).

## 7. Promoción numérica y operaciones tipadas {#conversions}

Una asignación o argumento puede ampliar `Int` o `UInt` a `Long`, `Float`, `Double` o `Decimal`. Un `Long` puede pasar a `Float`, `Double` o `Decimal`. Un `Float` puede pasar a `Double`. Una conversión a coma flotante puede redondear. Los valores `UInt` se extienden con ceros. Los enteros con signo conservan el signo.

En aritmética mixta se escoge `Decimal` cuando el otro operando es entero. Mezclar `Decimal` con `Float` o `Double` exige conversión explícita. En los demás casos se elige primero `Double`, luego `Float` y luego `Long`. La aritmética entre `UInt` y un entero con signo exige conversión explícita. Un operador de comparación produce `Bool`, aunque se promocionen sus operandos.

Cada operación enlazada conserva su posición, operandos en orden y tipo de resultado. `AndThen` y `OrElse` solo evalúan el segundo operando si el primero no determina el resultado. `Select` y `Match` solo ejecutan la alternativa elegida. Un destino que no puede representar una instrucción debe rechazar el programa. El texto de `ir` es de diagnóstico y puede variar entre versiones.

## 8. Propiedad explícita de agregados {#ownership}

Las operaciones de `vela.core.ownership` deben inicializar directamente un `let` en una función. `own` recibe un agregado nuevo. Los argumentos de construcción deben ser escalares o nuevos. Un nombre de agregado existente, una referencia oculta en una lista y el resultado de una función arbitraria no prueban propiedad exclusiva.

| Operación | Condición | Efecto |
| --- | --- | --- |
| `borrow(x)` | Propietario válido sin préstamo exclusivo | Permite leer campos y elementos escalares. |
| `borrow_mut(x)` | Propietario válido sin préstamos vivos | Solo el préstamo puede leer o modificar los campos o elementos mutables. |
| `move(x)` | Propietario local sin préstamos vivos, mismo nivel de bucle | Invalida el nombre anterior y crea otro propietario. |

El análisis conserva los préstamos hasta el último uso de su región. Un uso en un bucle cuenta hasta la salida del bucle. Una transferencia posible en cualquier rama invalida al propietario en la unión. Las cláusulas de excepción y limpieza incluyen los movimientos anteriores. Un préstamo no puede atravesar `await`, quedar capturado en una función anónima, almacenarse, devolverse ni convertirse en propietario. Se permiten llamadas síncronas de Vela sin genéricos ni FFI con todos los argumentos posicionales. El análisis propaga los permisos al destino resuelto, incluso en recursión. Un argumento exclusivo no se puede repetir. La infracción produce `VEL3049`. Las reglas de `ByteStream` de la sección 5 son independientes.

## 9. Contratos de interoperabilidad {#wire}

Los clientes deben compilarse con el encabezado del destino. En los perfiles de 64 bits comprobados, `vela_text` ocupa 16 bytes. `vela_buffer` ocupa 32 bytes y contiene puntero, longitud, capacidad e identificador de asignador en los desplazamientos 0, 8, 16 y 24. `vela_decimal` contiene cuatro palabras de 32 bits en orden bajo, medio, alto y banderas. El estado es un entero de 32 bits. El éxito vale 0. Los códigos 1 a 7 indican argumento inválido, UTF-8 inválido, propietario incorrecto, tipo incorrecto, identificador obsoleto, cancelación y tiempo agotado. El error interno vale 255.

En los búferes compuestos de ABI v3, los números se escriben en orden little-endian. Un arreglo comienza con un recuento de 32 bits con signo. Una opción comienza con un byte 0 o 1 y solo contiene valor si el byte es 1. Un texto lleva su longitud en bytes de 32 bits y el contenido UTF-8. El lector acepta hasta 1.000.000 de elementos y 16 MiB por texto. Debe rechazar longitudes inválidas, valores truncados y bytes sobrantes. El tipo del elemento viene de la firma.

Para el perfil LLVM portable se expanden los registros en profundidad y en orden de declaración. La función externa recibe un puntero de salida válido, alineado y distinto por cada hoja del resultado. Un callback que usa registros recibe sus hojas en el mismo orden y escribe cada hoja de un registro de resultado en un puntero de salida. Una hoja que no escribe vale cero. El encabezado generado las convierte en estructuras de C y al revés.

El cliente debe conservar el contexto del callback hasta liberar el enlace. Las invocaciones de un enlace pueden solaparse o anidarse. La liberación falla mientras hay una invocación en curso. Las invocaciones ven todo lo que se escribió antes de enlazar, y tras una liberación correcta se ve todo lo que ellas escribieron. Las funciones de enlace devuelven falso para operaciones inválidas y limpian el enlace antes de llamar al destructor opcional. No se permite desenrollar la pila a través de C ni conservar una copia activa del descriptor.

## 10. Hilos y memoria {#memory}

Vela no tiene variables globales, y todos los hilos pueden leer las constantes. Dos tareas solo comparten memoria cuando ambas llegan a la misma variable capturada, campo, elemento o colección. Una lambda captura la variable, no su valor.

Estas operaciones ordenan el trabajo de dos tareas. Todo lo que hizo la primera columna es visible para la segunda.

| Antes | Después |
| --- | --- |
| Instrucciones antes de `task_group_spawn` | El trabajo |
| El trabajo de un grupo | Instrucciones después de `await task_group_join_async`, también cuando informa de un fallo del trabajo |
| Instrucciones antes de llamar a una función async | La función |
| Una función async | Instrucciones después de su `await` |
| Instrucciones antes de enviar un valor a un canal | Instrucciones después de recibir ese valor |
| Instrucciones antes de `close` | Instrucciones después de que un receptor sabe que el canal está cerrado |
| Instrucciones antes de `mutex_unlock` | Instrucciones después del siguiente `mutex_lock`, o de un `mutex_try_lock` que devuelve verdadero |
| Instrucciones antes de `rwlock_write_unlock` | Instrucciones después del siguiente bloqueo de lectura o escritura |
| Instrucciones antes de `rwlock_read_unlock` | Instrucciones después del siguiente bloqueo de escritura |
| Instrucciones antes de `cancel` | Instrucciones después de que `is_cancelled` devuelve verdadero, o de que una operación informa de la cancelación |
| La creación de un servicio singleton | Todos los usos del servicio |
| Instrucciones antes de un bucle de `vela.core.parallel` | Todas las iteraciones |
| Todas las iteraciones | Instrucciones después del bucle, también cuando informa de un fallo |

Las instrucciones de una tarea conservan su orden, también cuando continúa en otro hilo después de un `await`. Una espera que termina porque se canceló su propia `Cancellation` no ordena nada, porque el trabajo puede seguir en marcha.

Dos accesos al mismo lugar son una **carrera de datos** cuando al menos uno escribe y ninguna de estas operaciones los ordena. Un programa no debe tener carreras de datos. Sin ellas, su resultado es el de algún orden de sus instrucciones. Con una:

- Un programa que espera a que cambie una variable puede esperar para siempre.
- La lectura de un `Bool`, `Int`, `UInt`, `Float` o `Text`, o de una clase, función o colección, devuelve un valor que alguna tarea escribió. También la de un registro desde una variable o desde un campo de una clase, y sus campos están completos.
- La lectura de un `Long`, `Double`, `Decimal`, `Double4`, tupla, struct, valor opcional, `Result` o variante de enum puede mezclar dos escrituras. También la de un registro desde una colección, una tupla, una struct, un valor opcional, o una variable o un campo cuyo tipo es un parámetro de tipo.
- Una colección que una tarea cambia mientras otra la usa puede perder elementos o producir una excepción. Lo mismo ocurre con un archivo, una conexión o un formulario.
- Un valor mezclado puede causar una excepción más tarde. El programa conserva todas sus comprobaciones, como la de un índice, y nunca lee memoria de otros objetos.

`Channel`, `Mutex`, `RwLock`, `TaskGroup` y `Cancellation` aceptan llamadas de varios hilos. El hilo que toma un bloqueo de lectura o escritura debe liberarlo, así que no uses `await` mientras lo tienes. Cualquier tarea puede liberar un mutex.

Las funciones del perfil portable no tienen variables compartidas. Varios hilos pueden llamar a la vez a una función exportada cuando cada uno pasa punteros de salida distintos. La sección 9 contiene las reglas de los callbacks.

Ejemplos de conformidad — `examples/integration/memory-model.vela` repite estas reglas muchas veces. La CI lo ejecuta en Windows y Linux con procesadores x64, y en Linux y macOS con procesadores ARM64.

## 11. Conformidad y límites {#conformance}

`CompilerContractTests` comprueba préstamos y conversiones. `eng/tests/portable-control.mjs` verifica trampas, resultados y aritmética. `eng/tests/native-abi.ps1` comprueba tamaños, posiciones, huellas de clientes y ejecución antes y después de una actualización aditiva. La compatibilidad se evalúa por biblioteca, versión de ABI, sistema operativo y arquitectura. Hay evidencia local para Windows x64 y Linux x64. macOS requiere un resultado de CI. La matriz no autoriza intercambiar binarios entre plataformas.

Siguen abiertas las garantías para otras combinaciones de plataformas y versiones. Consulta el [plan de trabajo](../overview/evolucion).
