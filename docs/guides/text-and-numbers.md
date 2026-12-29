---
title: Text and numbers
description: Read a table from text, sort and add its rows, write aligned amounts, and walk a long text without copies.
---

# Text and numbers

The core library has the everyday functions on text, numbers and collections. No package is needed: include `vela.core.text` and `vela.core.math`.

::: info Since Vela 0.9.0
These programs need Vela 0.9.0 or later.
:::

## Read, sort and format {#report}

This program reads sales from a text, skips the line with a wrong number, sorts the rest and writes a report.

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

- `text.lines` accepts the line breaks of every system, and the last one does not add an empty line.
- A `try_` function returns an optional value. The program decides what to do with a wrong number.
- `sort_by` and `sort_with` keep the order of equal elements, so two sorts one after the other give an order with two criteria. Do the least important one first.
- `"Eva"` comes before `"ana"` because text is compared by its codes, and capital letters have lower ones. Sort by `text.to_lower_invariant(name)` to ignore the difference.

## Walk a long text {#builder}

This program counts words. It reads the text one code at a time and reuses one `TextBuilder` for the words and another for the report.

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

- `text.code_at` returns a number and creates no text, so a loop over a long text uses no memory.
- `value = value + part` in a loop copies the text each time. A `TextBuilder` copies each part once. Use it when the number of parts is not small. For a list of parts, `text.join` is enough.
- A function can create its own `TextBuilder`, fill it and return `to_text()`. When nothing else has the builder, the thread uses its memory again for the next text. To write many parts in one long text, pass the builder to the functions instead: each part is written once.
- `counts.get_or(word, 0)` replaces a search with `contains` and another one with the index.

## Round amounts {#rounding}

`math.round(value, decimals)` moves the halves away from zero, as most invoices do. `math.round_even` moves them to the even number, as many banks do. `text.format_decimal` writes the decimals that you ask for and also rounds.

```vela
print(math.round(2.345m, 2));           // 2.35
print(math.round_even(2.345m, 2));      // 2.34
print(text.format_decimal(5m, 2));      // 5.00
print(math.round(1.005, 2));            // 1
print(math.round(1.005m, 2));           // 1.01
```

Use `Decimal` for money. The `Double` that is written `1.005` is a little less than 1.005, so it rounds down.

## When something is wrong {#failures}

A separator that is empty, a position outside the text, a part outside the list and a sum that does not fit raise a failure with the line of your program. The [guide to failures](./failures) shows how to catch it. To use another value when something is missing, write `value_or`:

```vela
let port = text.try_parse_int(env.get_or("PORT", "")).value_or(8080);
```

The reference has every function of [text](../reference/core-modules#text) and [numbers](../reference/core-modules#math), and every method of the [collections](../language/collections#list-operations).
