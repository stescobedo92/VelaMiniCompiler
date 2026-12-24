---
title: "Elegir colecciones según su comportamiento"
description: "Compara el orden, las claves repetidas, la expulsión de entradas, los prefijos y los componentes conexos con programas ejecutables."
---

# Elegir colecciones según su comportamiento

Ejecuta estos programas desde el [directorio del código de 0.10.0](./#setup). Las dos primeras pruebas muestran cómo cambia el orden de lectura con cada estructura.

## Índice, cola o pila {#basic}

~~~powershell
vela run examples/collections.vela
$LASTEXITCODE
~~~

<<< @/../examples/collections.vela

La cola extrae `5` y la pila extrae `8`. Las dos últimas líneas son `9` y `11` porque se sustituyó el primer elemento del vector. **El código de salida 2 es intencional.** El programa devuelve `values.count`. Para usarlo como prueba en integración continua, sustituye esa línea en tu copia por estas dos.

~~~vela
assert values.count == 2;
return 0;
~~~

## Ordenar claves o priorizar trabajo {#ordered}

~~~sh
vela run examples/collections-extended.vela
~~~

<<< @/../examples/collections-extended.vela

| Operación | Resultado esperado |
| --- | --- |
| `SortedMap` / `SortedSet` | Primera clave `ada` y niveles en orden `10, 20, 30` |
| `Deque` | Al sacar `a` quedan dos entradas con `c` al final |
| `PriorityQueue` | Extrae `1` y consulta `3` sin retirarlo |
| `LinkedList` | Al eliminar `edit` quedan `open` y `save` |

## Guardar, buscar y agrupar {#lookup}

~~~sh
vela run examples/collections-advanced.vela
~~~

<<< @/../examples/collections-advanced.vela

Actualizar `build` cambia su duración a `25` y conserva su posición. El multimap tiene dos claves y tres valores. Al consultar `a`, la siguiente expulsión de la caché afecta a `b`. El prefijo más largo de `cardinal` es `card`. El grafo termina con dos componentes. Añade `network.union("c", "d");` antes de la última impresión y comprueba que solo queda uno.

Consulta los métodos en la [referencia de colecciones](../language/collections) y las listas de registros en [JSON anidado](./data-formats).
