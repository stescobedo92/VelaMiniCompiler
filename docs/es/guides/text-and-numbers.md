---
title: Texto y números
description: Lee una tabla desde un texto, ordena y suma sus filas, escribe importes alineados y recorre un texto largo sin copias.
---

# Texto y números

La biblioteca base tiene las funciones de uso diario para texto, números y colecciones. No hace falta ningún paquete: incluye `vela.core.text` y `vela.core.math`.

::: info Desde Vela 0.9.0
Estos programas necesitan Vela 0.9.0 o posterior.
:::

## Leer, ordenar y dar formato {#report}

Este programa lee ventas desde un texto, omite la línea con un número incorrecto, ordena las demás y escribe un informe.

```powershell
vela run examples/sales-report.vela
```

<<< @/../examples/sales-report.vela{vela}

```text
Skipped: Leo;three;1
Eva............20.50
Eva.............0.10
ana.............5.00
Total..........25.60
Tax.............4.10
Average.........8.53
Customers: Eva, ana
```

- `text.lines` acepta los saltos de línea de todos los sistemas, y el último no añade una línea vacía.
- Una función `try_` devuelve un valor opcional. El programa decide qué hacer con un número incorrecto.
- `sort_by` y `sort_with` conservan el orden de los elementos iguales, así que dos ordenaciones seguidas dan un orden con dos criterios. Haz primero la menos importante.
- `"Eva"` va antes que `"ana"` porque el texto se compara por sus códigos, y los de las mayúsculas son menores. Ordena por `text.to_lower_invariant(name)` para ignorar la diferencia.

## Recorrer un texto largo {#builder}

Este programa cuenta palabras. Lee el texto código a código y reutiliza un `TextBuilder` para las palabras y otro para el informe.

```powershell
vela run examples/word-count.vela
```

<<< @/../examples/word-count.vela{vela}

```text
the   ####
cat   ##
dog   ##
Different words: 7
Longer than three letters: slept
Position of 'dog': 2
```

- `text.code_at` devuelve un número y no crea ningún texto, así que un bucle sobre un texto largo no usa memoria.
- `value = value + part` en un bucle copia el texto cada vez. Un `TextBuilder` copia cada parte una sola vez. Úsalo cuando el número de partes no sea pequeño. Para una lista de partes basta `text.join`.
- Una función puede crear su propio `TextBuilder`, llenarlo y devolver `to_text()`. Si nadie más tiene ese `TextBuilder`, el hilo vuelve a usar su memoria para el texto siguiente. Para escribir muchas partes en un texto largo, pasa el `TextBuilder` a las funciones: cada parte se escribe una sola vez.
- `counts.get_or(word, 0)` sustituye una búsqueda con `contains` y otra con el índice.
- `counts[word] = counts.get_or(word, 0) + 1` busca la palabra una sola vez cuando los valores son `Int` o `Long`. Lo mismo hace `if counts.contains(word) { counts[word] += n; } else { counts[word] = n; }`, con la misma `n` en los dos sitios.
- Después de una instrucción `if ages.contains(name)`, las lecturas de `ages[name]` que estén cerca no vuelven a buscar si el valor es pequeño, como un número, un texto o un objeto, y nada de lo que hay entre medias puede cambiar el mapa ni el nombre. Casi todas las llamadas que haya entre medias cuentan como un cambio, y también `await`, `defer` y el final de un bloque `try`. Unas pocas no cuentan, como `print`, las funciones de `vela.core.math` y `vela.core.text`, o `append` en un parámetro que es una lista o en una lista nueva. Un `struct` se busca cada vez, también dentro de una tupla o de un `Option`, porque cada lectura da otra copia. Si lees el valor muchas veces, o es un `struct`, guárdalo en una variable: `let age = ages[name];`.
- Un `if` que da un valor busca dos veces, como en `let age = if ages.contains(name) { ages[name] } else { 0 };`. Escribe `let age = ages.get_or(name, 0);`.

## Redondear importes {#rounding}

`math.round(value, decimals)` aleja las mitades de cero, como hacen casi todas las facturas. `math.round_even` las lleva al número par, como hacen muchos bancos. `text.format_decimal` escribe los decimales que pides y también redondea.

```vela
print(math.round(2.345m, 2));           // 2.35
print(math.round_even(2.345m, 2));      // 2.34
print(text.format_decimal(5m, 2));      // 5.00
print(math.round(1.005, 2));            // 1
print(math.round(1.005m, 2));           // 1.01
```

Usa `Decimal` para el dinero. El `Double` que se escribe `1.005` es un poco menor que 1.005, así que redondea hacia abajo.

## Cuando algo está mal {#failures}

Un separador vacío, una posición fuera del texto, una parte fuera de la lista y una suma que no cabe producen un fallo con la línea de tu programa. La [guía de fallos](./failures) muestra cómo capturarlo. Para usar otro valor cuando falta algo, escribe `value_or`:

```vela
let port = text.try_parse_int(env.get_or("PORT", "")).value_or(8080);
```

La referencia tiene todas las funciones de [texto](../reference/core-modules#text) y [números](../reference/core-modules#math), y todos los métodos de las [colecciones](../language/collections#list-operations).
