---
title: JSON
description: Escribe y lee registros como JSON, con campos opcionales, enums y mapas, y dile a un cliente qué falla en su petición.
---

# JSON

El compilador escribe el código que lee y escribe cada tipo, así que un programa no necesita una lista de campos ni reflexión. Un texto solo se acepta cuando tiene exactamente los campos del registro.

::: info Desde Vela 0.9.0
Los campos opcionales, los enums, los mapas, los arreglos, los registros genéricos, `json.read` y `json.read_partial` necesitan Vela 0.9.0 o posterior. `json.serialize` y `json.deserialize` ya existían para registros y listas.
:::

## Ejecutar un programa completo {#example}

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

## Elegir una función {#functions}

| Función | Resultado | Úsala para |
| --- | --- | --- |
| `json.serialize(value)` | `Text` | Una respuesta, un archivo |
| `json.read<T>(text)` | `Result<T, Text>` | Una petición: el error dice qué falla y dónde |
| `json.deserialize<T>(text)` | `Option<T>` | Un texto cuando el motivo no importa |
| `json.read_partial<T>(text)` | `Result<T, Text>` | La respuesta de otro servicio, que puede tener campos que el programa no conoce |

`T` es un registro, una lista, un arreglo o un mapa.

`json.read_partial` ignora solo los campos que un registro no tiene. Un campo que falta, que aparece dos veces o que tiene otro tipo sigue siendo un error.

El error tiene los nombres de tus campos, la posición en una lista y el tipo que se esperaba. Nunca repite un valor del texto. Repite un nombre desconocido solo cuando tiene hasta 64 letras, dígitos, `_` o `-`. Puedes enviar el error al cliente.

## Tipos {#types}

| Vela | JSON |
| --- | --- |
| `Text`, `Bool` | Texto, `true` o `false` |
| `Int`, `UInt`, `Long`, `Float`, `Double`, `Decimal` | Un número que cabe en el tipo. `1.0` no es un `Int`. |
| `Uuid`, `Date`, `Instant` | Texto como `2026-12-23` o `2026-12-23T10:00:00Z` |
| `Bytes` | Texto en Base64 |
| `Secret` | Texto cuando se lee, y siempre `"***"` cuando se escribe |
| `T?` | El valor, o `null` |
| Enum sin datos | El nombre del caso, con las mismas mayúsculas |
| `List<T>`, `Array<T>` | Una lista |
| `HashMap<Text, T>` | Un objeto con cualquier nombre |
| Registro, también genérico como `Page<Order>` | Un objeto |

- Un campo `T?` puede faltar o ser `null`. `json.serialize` siempre lo escribe, con `null` cuando no tiene valor.
- `@required` rechaza un `Text` vacío o que solo tiene espacios, y `@max_length(40)` uno más largo.
- Un registro puede contenerse a sí mismo dentro de una lista o de un campo opcional. Un texto puede tener hasta 64 niveles.
- Los enums con datos, las clases y las demás colecciones no tienen JSON. El compilador informa `VEL3045`.
- Un número infinito, o que no es un número, no se puede escribir. `json.serialize` lanza `VelaFormatException`.

`http.contract` usa los mismos tipos para describir una ruta en OpenAPI. Ahí un campo opcional es `nullable` y no está en `required`. Un registro que se contiene a sí mismo no tiene esquema.
