---
title: "Documentos tipados y flujos binarios"
description: "Valida JSON anidado, lee la configuración YAML de un servicio y prueba UUID, fechas, XML, expresiones regulares y bytes."
---

# Documentos tipados y flujos binarios

Abre el [código de 0.7.0](./#setup). Ejecuta esta página desde `examples/integration`. El primer programa busca la carpeta `migrations` en ese directorio.

~~~sh
cd examples/integration
vela test typed-data.vela
vela run typed-data.vela
~~~

## Serializar y recuperar una cesta y un adjunto {#json}

<<< @/../examples/integration/typed-data.vela

Las dos pruebas son `nested_json` y `query_records`. El programa ejecuta ambas e imprime `typed data OK`. Sigue el segundo producto desde la entrada hasta la salida.

1. `Basket` contiene un `Product` destacado, una lista de productos y etiquetas de texto. Después de deserializar, `decoded.products[1].name` debe valer `Pear`.
2. Un elemento nulo invalida la lectura completa de `List<Product>`. Comprueba `has_value` o usa `match` antes de acceder al resultado opcional de una entrada externa.
3. El adjunto incluye un UUID, una fecha y los bytes UTF-8 de `café`. Compara los valores recuperados y revisa las [sentencias y migraciones de SQLite](./sql-engines#sqlite).

Para validar una petición, compara los [contratos de la API de tareas](../overview/tareas#contratos-de-entrada-y-salida) con sus [entradas inválidas](../overview/tareas#rechazar-entradas-invalidas).

## Leer la configuración de un servicio {#yaml}

Este es el documento incluido en `config.vela`. El ejemplo funciona sin un archivo de configuración externo.

~~~yaml
service:
  ports: [8080, 8081]
  name: Vela
~~~

~~~sh
vela run config.vela
~~~

<<< @/../examples/integration/config.vela

`get_path` obtiene el segundo puerto como texto. `deserialize<Config>` produce un entero en el índice 1. El ejemplo comprueba ambos y después prueba un contenedor genérico, un arreglo, un mapa, listas y valores opcionales antes de imprimir `Vela`.

| Cambio | Comportamiento esperado |
| --- | --- |
| `ports: [8080, '8081']` | El número entre comillas invalida la lista de enteros. |
| `name: abcdefghijklm` | El nombre supera `@max_length(12)`. |
| `data: 9` | `Envelope<Int>` admite que falte la nota opcional. |

Revisa los [límites del documento y las construcciones rechazadas](../overview/next#yaml) antes de aceptar YAML de terceros.

## Leer varios documentos con valores compartidos {#yaml-documents}

::: info Después de Vela 0.7.0
La versión 0.7.0 no tiene `deserialize_all`, alias, `<<` ni etiquetas, y rechaza estos documentos.
:::

Este archivo tiene dos documentos. El primero escribe una sola vez los ajustes comunes: `&defaults` les da un nombre, `*defaults` los repite y `<<` los añade a otro mapa.

<<< @/../examples/integration/deployments.yaml

~~~sh
vela test deployments.vela
vela run deployments.vela
~~~

El programa imprime `shop:2.4: 2 server(s)` y `17: 0 server(s)`.

<<< @/../examples/integration/deployments.vela

| Parte del archivo | Resultado |
| --- | --- |
| `test: *defaults` | El servidor `test` tiene los mismos valores que `defaults`. |
| `<<: *defaults` con `replicas: 3` | El servidor `live` tiene 3 réplicas y toma la imagen de `defaults`. Ganan las claves del propio mapa, esté donde esté `<<`. |
| `image: !!str 17` | La imagen es el texto `17`. Sin la etiqueta es un número, y `Text` lo rechaza. |
| `---` | Empieza otro documento. `deserialize_all<Settings>` devuelve una lista con un valor por cada uno. |

`deserialize<T>` sigue leyendo exactamente un documento. Si un documento no es válido, `deserialize_all<T>` no devuelve nada, así que el programa nunca trabaja con medio archivo.

## Probar flujos binarios y analizadores {#streams}

~~~sh
vela test standard-data.vela
~~~

<<< @/../examples/integration/standard-data.vela

- `binary_stream` escribe `00 FF 01`, vuelve al principio y lee con un token de cancelación. El producto escalar es `0² + 255² + 1² = 65026`.
- `data_types` verifica un UUID de ida y vuelta, acepta el 29 de febrero en 2028, lo rechaza en 2027 y comprueba el final de un flujo.
- `bounded_parsers` extrae un elemento y un atributo XML. Tanto una expresión regular inválida como un documento XML con DTD devuelven una opción vacía.

Vuelve a la raíz del repositorio con `cd ../..` antes de continuar con la [propiedad de recursos](./native-targets#ownership).
