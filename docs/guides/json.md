---
title: JSON
description: Write and read records as JSON, with optional fields, enums and maps, and tell a client what is wrong with a request.
---

# JSON

The compiler writes the code that reads and writes each type, so a program needs no list of fields and no reflection. A text is accepted only when it has exactly the fields of the record.

::: info Since Vela 0.9.0
Optional fields, enums, maps, arrays, generic records, `json.read` and `json.read_partial` need Vela 0.9.0 or later. `json.serialize` and `json.deserialize` already existed for records and lists.
:::

## Run a complete program {#example}

```powershell
vela run examples/json-records.vela
```

<<< @/../examples/json-records.vela{vela}

```text
{"id":7,"customer":"Ana","email":null,"status":"Paid","lines":[{"product":"Tea","amount":2,"note":"no sugar"}],"labels":{"source":"web"}}
order 7 of Ana, email: none
order 8 of Eva, email: none
wrong request: labels: the field is missing
wrong request: customer: it must not be empty
wrong request: status: expected one of Pending, Paid
wrong request: lines[0].amount: expected an Int
wrong request: unknown field 'admin'
True
```

## Choose a function {#functions}

| Function | Result | Use it for |
| --- | --- | --- |
| `json.serialize(value)` | `Text` | An answer, a file |
| `json.read<T>(text)` | `Result<T, Text>` | A request: the error says what is wrong and where |
| `json.deserialize<T>(text)` | `Option<T>` | A text when the reason does not matter |
| `json.read_partial<T>(text)` | `Result<T, Text>` | The answer of another service, which can have fields that the program does not know |

`T` is a record, a list, an array or a map.

`json.read_partial` ignores only the fields that a record does not have. A field that is missing, that appears twice or that has another type is still an error.

The error has the names of your fields, the position in a list and the type that was expected. It never repeats a value of the text. It repeats an unknown name only when it has up to 64 letters, digits, `_` or `-`. You can send the error to the client.

## Types {#types}

| Vela | JSON |
| --- | --- |
| `Text`, `Bool` | Text, `true` or `false` |
| `Int`, `UInt`, `Long`, `Float`, `Double`, `Decimal` | A number that fits in the type. `1.0` is not an `Int`. |
| `Uuid`, `Date`, `Instant` | Text such as `2026-12-23` or `2026-12-23T10:00:00Z` |
| `Bytes` | Text in Base64 |
| `Secret` | Text when it is read, and always `"***"` when it is written |
| `T?` | The value, or `null` |
| Enum without data | The name of the case, with the same capital letters |
| `List<T>`, `Array<T>` | A list |
| `HashMap<Text, T>` | An object with any names |
| Record, also generic such as `Page<Order>` | An object |

- A field `T?` can be absent or `null`. `json.serialize` always writes it, with `null` when it has no value.
- `@required` refuses a `Text` that is empty or has only spaces, and `@max_length(40)` a longer one.
- A record can contain itself inside a list or an optional field. A text can have up to 64 levels.
- Enums with data, classes and other collections have no JSON. The compiler reports `VEL3045`.
- An infinite number, or one that is not a number, cannot be written. `json.serialize` raises `VelaFormatException`.

`http.contract` uses the same types to describe a route in OpenAPI. There an optional field is `nullable` and is not in `required`. A record that contains itself has no schema.
