---
title: Fecha y hora
description: Trabaja con momentos exactos, zonas horarias y fechas del calendario, y guárdalos en JSON y en bases de datos.
---

# Fecha y hora

Vela tiene dos tipos. Un `Instant` es un momento exacto, el mismo en todos los países. Un `Date` es un día del calendario, sin reloj.

| Uso | Tipo | Ejemplo |
| --- | --- | --- |
| Cuándo ocurrió algo, o cuándo empieza | `Instant` | Un pago, una línea de un log, el inicio de una reunión |
| Un día que es igual para todos | `Date` | Un cumpleaños, la fecha de una factura |

::: info Desde Vela 0.9.0
El tipo `Instant`, `date.today` y las demás funciones de esta página necesitan Vela 0.9.0 o posterior. `date.parse`, `date.add_days` y `date.to_text` ya existían.
:::

## Ejecutar un programa completo {#example}

```powershell
vela run examples/date-and-time.vela
```

<<< @/../examples/date-and-time.vela{vela}

```text
2026-12-23T16:00:00Z
2026-12-23 10:00 -06:00
23 December 2026, 17:00
True
5400
2027-02-28
39
7
{"title":"Planning","starts_at":"2026-12-23T16:00:00Z","invoice_date":"2027-01-31"}
True
False
that time zone does not exist
```

## Instantes {#instants}

`time.now()` da el momento actual. `time.parse(text)` lee ISO 8601, como `2026-12-23T10:00:00-06:00` o `2026-12-23T16:00:00Z`. El texto necesita `Z` o un desfase: sin él no dice qué momento es, y `parse` no da nada.

`print` y `time.to_text` siempre escriben UTC, con `Z` al final.

- Compara dos instantes con `<`, `<=`, `>`, `>=`, `==` y `!=`. Un instante también puede ser la clave de un mapa y el elemento de una colección ordenada.
- `time.add_milliseconds`, `time.add_seconds` y `time.add_days` dan otro instante. El número puede ser negativo. `add_days` suma exactamente 24 horas por cada día, así que el reloj de un país que cambia de hora ese día muestra otra hora.
- `time.seconds_between(start, end)` y `time.milliseconds_between(start, end)` son positivos cuando `end` es posterior.
- `time.from_unix_milliseconds` y `time.to_unix_milliseconds` intercambian instantes con otros sistemas.

Un instante tiene una precisión de un microsegundo, igual que PostgreSQL, así que un valor que vuelve de la base de datos es igual al que guardaste. Los años van del 1 al 9999. Una operación que sale de ellos lanza `VelaOverflowException`.

## Zonas horarias {#zones}

Un servidor suele funcionar en UTC y tu equipo no. Por eso ninguna función usa la zona del equipo: siempre la escribes tú.

```vela
print(time.format(time.now(), "yyyy-MM-dd HH:mm", "America/Mexico_City"));
print(date.to_text(date.today("Europe/Madrid")));
```

Usa los nombres de IANA, como `America/Mexico_City`, o `UTC`. Funcionan en Windows, Linux y macOS, también en programas nativos. Un nombre que no existe lanza `VelaFormatException`.

| Patrón | Resultado |
| --- | --- |
| `yyyy`, `MM`, `dd` | Año, mes y día |
| `HH`, `mm`, `ss`, `fff` | Hora de 00 a 23, minuto, segundo y milisegundos |
| `MMMM`, `dddd` | Nombre del mes y del día, en inglés |
| `zzz` | Desfase, como `-06:00` |
| `'texto'` | El texto entre las comillas |

- A un contenedor Linux pequeño le pueden faltar las zonas horarias. Instala el paquete `tzdata`.
- Windows necesita Windows 10 versión 1709, Windows Server 2019 o posterior. Conoce las reglas de los años recientes, así que un momento de hace varias décadas puede mostrar otra hora que en Linux.

## Fechas {#dates}

| Función | Resultado |
| --- | --- |
| `date.today(zone)` | El día en esa zona ahora |
| `date.from_parts(year, month, day)` | Una fecha. Un día que no existe lanza `VelaFormatException` |
| `date.parse(text)`, `date.to_text(value)` | Desde y hacia `yyyy-MM-dd` |
| `date.year`, `date.month`, `date.day` | Las partes como números |
| `date.weekday(value)` | De 1, lunes, a 7, domingo, como en ISO 8601 |
| `date.add_days(value, count)`, `date.add_months(value, count)` | Otra fecha. Un mes después del 31 de enero es el último día de febrero |
| `date.days_between(start, end)` | El número de días, positivo cuando `end` es posterior |

Las fechas también se comparan con `<` y `==`. Usa `date.to_text` para imprimir una.

Esto da el día de un instante en una zona:

```vela
let day = date.parse(time.format(moment, "yyyy-MM-dd", "America/Mexico_City")).value;
```

## JSON y bases de datos {#data}

Un `Instant` puede ser el campo de un registro en JSON, en YAML y en una consulta tipada.

| Lugar | Se escribe como |
| --- | --- |
| JSON y YAML | Texto, como `"2026-12-23T16:00:00Z"` |
| PostgreSQL y DuckDB | `TIMESTAMPTZ` |
| SQLite | `TEXT`, siempre con seis decimales, para que el orden del texto sea el orden del tiempo |

- Una columna `TIMESTAMP` sin zona horaria no dice qué momento es. Leerla como `Instant` produce un fallo. Usa `TIMESTAMPTZ`.
- `CURRENT_TIMESTAMP` de SQLite tampoco tiene zona. Escribe el valor desde el programa, o usa este valor predeterminado:

```sql
CREATE TABLE visit (
    starts_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%f000Z', 'now'))
);
```

## Medir el tiempo transcurrido {#elapsed}

El reloj de un equipo puede retroceder cuando se corrige. Para saber cuánto tarda algo, usa `time.monotonic_ticks`, que nunca lo hace:

```vela
let start = time.monotonic_ticks();
work();
print(time.elapsed_milliseconds(start, time.monotonic_ticks()));
```

Para algo corto, `time.elapsed_microseconds` da el mismo tiempo en millonésimas de segundo.
