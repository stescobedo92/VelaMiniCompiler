---
title: "Publicar y consumir paquetes"
description: "Describe una biblioteca, publícala en un registro y úsala en otro proyecto con restauraciones verificadas."
---

# Publicar y consumir paquetes

Un registro es un sitio web y una fuente de paquetes. Las personas lo visitan y `vela package` publica y restaura con él. Esta guía publica una biblioteca pequeña y después la usa en una aplicación. Ambas son proyectos completos del repositorio, en `examples/packages/receipt-text` y `examples/packages/shop-receipt`.

Los comandos usan `https://packages.example/v3/index.json`. Cámbialo por la dirección que muestra tu registro o [ejecuta uno propio](/es/guides/run-registry).

## 1. Describir la biblioteca {#describe}

::: code-group

<<< @/../examples/packages/receipt-text/vela.toml [vela.toml]

<<< @/../examples/packages/receipt-text/src/lib.vela [src/lib.vela]

<<< @/../examples/packages/receipt-text/tests/receipt.vela [tests/receipt.vela]

:::

Las funciones empiezan por la última parte del nombre del paquete. `examples.receipt` declara `receipt_price` y quien lo usa llama a `receipt.price`.

Solo `name`, `version` y `kind` son obligatorios. El resto es lo que muestra la página del paquete.

| Clave | Contenido |
| --- | --- |
| `title`, `summary`, `description` | El nombre visible, una línea para los resultados de búsqueda y un texto más largo |
| `authors`, `tags`, `targets` | Listas separadas por comas |
| `license` | Un identificador SPDX, como `MIT` |
| `project_url`, `repository_url` | Enlaces `https` |
| `readme` | Un archivo Markdown. Si existe `README.md`, se usa ese |
| `icon` | Un archivo PNG de 128 KiB como máximo |
| `release_notes` | Los cambios de esta versión |

Los nombres usan minúsculas, dígitos, puntos, guiones y guiones bajos. `pack` convierte a minúsculas un nombre con mayúsculas, porque los registros no las distinguen.

## 2. Elegir el registro {#source}

Vela no incluye un registro predeterminado. Indica uno en cada comando con `--source` o elige el tuyo una sola vez.

```sh
vela package source https://packages.example/v3/index.json
```

`vela package source` muestra el registro elegido y `vela package source none` lo quita. La variable `VELA_REGISTRY_SOURCE` tiene prioridad, lo que resulta útil en CI. Los comandos siguientes suponen que ya elegiste uno.

## 3. Publicar {#publish}

Crea una cuenta en el sitio del registro y después una clave de API en la página de tu cuenta. Da a la clave solo los permisos necesarios, un patrón de nombres como `examples.*` y una fecha de caducidad. El sitio la muestra una sola vez. Si iniciaste sesión hace más de diez minutos, pide otra vez tu contraseña.

```sh
vela test examples/packages/receipt-text
vela package pack examples/packages/receipt-text
vela package login
vela package push examples/packages/receipt-text/artifacts/examples.receipt.1.0.0.vpkg
```

`pack` comprueba el archivo con las reglas del registro, por lo que un icono ausente o una licencia incorrecta se detectan antes de subirlo. `login` pide la clave sin mostrarla o la lee de la entrada estándar. En CI, define `VELA_API_KEY` en lugar de ejecutar `login`. No escribas una clave en un comando, porque otros usuarios del equipo pueden leer los argumentos de un programa y la consola los guarda en su historial.

Quien publica un nombre por primera vez es su propietario y puede invitar a otras personas desde la página del paquete. Ahí también ve las invitaciones sin responder y puede retirarlas. Un registro puede rechazar un nombre nuevo que se parece al de otra persona o que empieza con un [prefijo reservado](/es/registry-security), y el error dice el motivo. Una versión publicada no cambia nunca. Para corregir un error, publica otra versión y oculta o marca como obsoleta la incorrecta.

Un registro limita cuánto publica una cuenta al día y cuánto conserva en total. El error dice qué límite alcanzaste y cuándo se reinicia. Quien administra el registro puede dar otros [límites](/es/registry-security#quotas) a tu cuenta.

Si alguien conoce tu contraseña, cámbiala en la página de tu cuenta. Eso también borra tus claves de API, salvo que desmarques la casilla.

::: tip Dependencias de una biblioteca
Un paquete publicado solo puede depender de paquetes del mismo registro. Antes de empaquetar, cambia las dependencias `path` por versiones publicadas. `pack` indica las que faltan. Al restaurar se rechaza un paquete publicado que usa una ruta local o que nombra otro registro.
:::

`pack` no sigue enlaces. Se detiene cuando la licencia, el README, el icono, un archivo fuente o la carpeta `artifacts` es un enlace, porque podría publicar un archivo privado de tu equipo.

## 4. Confiar en el registro {#trust}

Cada restauración comprueba firmas. Vela necesita saber qué clave raíz firma el registro y lo pregunta una vez por registro. Sin una huella, el comando muestra la que sirve el registro y no confía en nada.

```sh
vela package trust
vela package trust --fingerprint 3f1c...e09a
```

Compara la huella con una que hayas recibido por otro canal, como la documentación de quien administra el registro o un compañero. Quien pueda reemplazar los archivos del registro también puede reemplazar la huella que aparece junto a ellos. A partir de este paso se rechaza una raíz distinta, salvo que sea una rotación firmada por la clave en la que confías.

## 5. Usar el paquete {#consume}

::: code-group

<<< @/../examples/packages/shop-receipt/vela.toml [vela.toml]

<<< @/../examples/packages/shop-receipt/src/main.vela [src/main.vela]

:::

En el repositorio, la aplicación usa la biblioteca que tiene al lado. Cámbiala por la versión publicada y ejecútala.

```sh
vela package search receipt
vela package remove examples.receipt examples/packages/shop-receipt
vela package add examples.receipt@^1.0.0 examples/packages/shop-receipt
vela run examples/packages/shop-receipt
```

```text
Coffee .............2.50
Vela book .........19.05
Total .............21.55
```

`add` descarga el paquete y sus dependencias, comprueba las firmas, escribe la dependencia con su registro en `vela.toml` y anota las versiones exactas en `vela.lock`. Si algo falla, ambos archivos quedan como estaban.

## 6. Restaurar y actualizar {#restore}

Guarda `vela.toml` y `vela.lock` en el repositorio. En otro equipo o en CI ejecuta lo siguiente.

```sh
vela package restore
vela build
```

`restore` instala las versiones de `vela.lock`, aunque haya otras más recientes o se haya ocultado alguna. La compilación no descarga nada y usa las copias restauradas.

`vela.lock` también contiene el SHA-256 de cada archivo, y solo se usa ese archivo. Una versión publicada no cambia nunca, por lo que `restore` se detiene cuando necesita una versión bloqueada y el registro tiene otro archivo para ella, aunque la firma sea válida. Un equipo que tiene el archivo correcto en su caché no pregunta al registro y sigue adelante. Pregunta qué ocurrió a quien mantiene el paquete o administra el registro. Para aceptar el archivo nuevo, borra la entrada de ese paquete en `vela.lock` y ejecuta `vela package restore`.

Un archivo de bloqueo escrito por una versión anterior de Vela no tiene resúmenes. Sigue siendo válido y el siguiente `restore` o `build` los agrega. Guárdalo otra vez en el repositorio.

```sh
vela package outdated
vela package update
vela package update examples.receipt --version ^2.0.0
```

`update` pasa a la versión más reciente que permite cada intervalo. Un intervalo como `^1.0.0` nunca elige una versión preliminar. Pídela de forma explícita, como en `examples.receipt@2.0.0-rc.1`, o usa un intervalo que contenga una, como `^2.0.0-rc.1`.

Una aplicación usa una sola versión de cada paquete. Cuando dos paquetes aceptan intervalos distintos, `restore` elige la versión más reciente que aceptan los dos. Por ejemplo, `^1.0.0` y `~1.2.0` dan la 1.2 más reciente, y el comando dice qué paquete lo decide:

```text
Note acme.core is at v1.2.4, because 'acme.beta' needs ~1.2.0
```

Una versión preliminar se elige solo cuando la aceptan todos los intervalos. Una versión que su autor ocultó se elige solo cuando uno de los paquetes nombra exactamente esa versión, o cuando `vela.lock` ya la tiene. Con `--offline`, que no puede preguntar al registro, cuenta como visible toda versión que esté en la caché. Si no hay ninguna versión para todos, el error nombra dos paquetes que se excluyen. Vela no vuelve por su cuenta a una versión anterior de uno de ellos: escribe en `vela.toml` el intervalo que quieres. El orden de las dependencias en ese archivo y la velocidad de la red no cambian el resultado.

El nombre de un paquete puede existir en dos registros con código distinto. Las dependencias de un paquete publicado vienen de su mismo registro, y es un error que dos paquetes pidan el mismo nombre a dos registros. Solo decide la aplicación: declara ese paquete en su `vela.toml` con el `source` en el que confías. `update` muestra cada paquete que cambia de registro.

## En CI {#ci}

```sh
export VELA_REGISTRY_SOURCE=https://packages.example/v3/index.json
vela package trust --fingerprint "$REGISTRY_FINGERPRINT"
vela package restore --locked
vela build --locked
```

`--locked` falla en lugar de modificar `vela.lock`. Ocurre cuando el archivo falta, cuando no corresponde a `vela.toml`, cuando tiene una versión que un intervalo no acepta y cuando un paquete no tiene resumen. Sin esa opción, `restore` corrige el archivo, y en CI nadie notaría que no se guardó en el repositorio.

`VELA_HOME` cambia de lugar la caché, los registros de confianza, el registro predeterminado y las credenciales guardadas. Conserva su directorio `cache` entre ejecuciones para no descargar los paquetes otra vez: `restore` comprueba lo que hay con `vela.lock` y solo pide al registro lo que falta.
