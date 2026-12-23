---
title: Secretos y cifrado
description: Guarda contraseñas, cifra valores, lee secretos sin mostrarlos y comprueba la firma de un mensaje.
---

# Secretos y cifrado

`vela.core.crypto` guarda contraseñas, cifra valores y comprueba firmas. `vela.core.secret` contiene un valor que el programa no debe mostrar. Las funciones eligen los algoritmos y sus parámetros, así que no hay que seleccionar un modo ni un nonce.

::: info Desde Vela 0.9.0
`vela.core.secret`, los tipos `Secret` y `CryptoKey`, y las funciones de esta página necesitan Vela 0.9.0 o posterior.
:::

## Ejecutar un programa completo {#example}

Este programa crea dos cuentas, comprueba una contraseña, mueve un valor cifrado a la cuenta equivocada y comprueba una firma.

```powershell
vela run examples/secrets-and-encryption.vela
```

<<< @/../examples/secrets-and-encryption.vela{vela}

```text
True
False
+52 55 1234 5678
this text was changed, or it belongs to another account
Settings { region = mx, signing_key = *** }
CryptoKey(***) ***
True
False
the program cannot start without PAYMENTS_KEY
```

## Contraseñas {#passwords}

`crypto.hash_password(password)` da un texto para guardar. La contraseña no se puede leer a partir de él. Dos llamadas dan dos textos distintos, porque cada uno tiene su propia sal aleatoria.

`crypto.verify_password(password, stored)` da un `PasswordCheck`:

| Miembro | Significado |
| --- | --- |
| `valid` | La contraseña es la del texto guardado |
| `needs_rehash` | La contraseña es válida, pero su texto guardado cuesta menos que uno nuevo. Llama a `hash_password` y guarda el resultado |

Un texto guardado que está dañado, o que otro programa escribió en otro formato, no es válido. No produce un fallo.

El texto guardado dice cómo se creó:

```text
$pbkdf2-sha256$i=600000$<sal>$<hash>
```

El algoritmo es PBKDF2 con HMAC-SHA-256, 600 000 iteraciones y 16 bytes de sal. Es lo que la [guía de OWASP sobre contraseñas](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html) recomienda para PBKDF2. La sal y el hash son Base64 sin relleno.

- Una comprobación ocupa un núcleo del procesador durante decenas de milisegundos a propósito. Limita cuántas veces puede intentarlo un cliente y la longitud del cuerpo que envía.
- Comprueba una contraseña también cuando la cuenta no existe, con el texto guardado de una contraseña que nadie conoce. De lo contrario, la respuesta más corta dice qué cuentas existen.
- La misma letra puede tener dos formas en Unicode, y son dos contraseñas distintas.
- `verify_password` rechaza un texto guardado con más de 6 000 000 de iteraciones, para que nadie pueda detener el programa con uno.

OWASP prefiere Argon2id, que además necesita mucha memoria en cada intento. Vela no lo incluye, porque .NET no lo tiene. El texto guardado nombra su algoritmo, así que una versión posterior puede añadir otro y seguir leyendo estos textos.

## Cifrado {#encryption}

`crypto.encrypt(key, text, context)` da un texto que una columna, un archivo o una URL aceptan. `crypto.decrypt(key, sealed, context)` da el texto original, o nada. `encrypt_bytes` y `decrypt_bytes` hacen lo mismo con `Bytes`.

El algoritmo es AES-256-GCM. Oculta el valor y también detecta cualquier cambio. `decrypt` no da nada con otra clave, otro contexto o un texto modificado, y no dice cuál de ellos fue.

### La clave {#key}

Crea la clave una vez, con un programa pequeño, y guárdala con los secretos del servidor:

```vela
print(crypto.key_to_base64(crypto.create_key()));
```

El programa la lee al iniciar:

```vela
fn load_key(name: Text) -> CryptoKey {
    return crypto.key_from_base64(secret.reveal(secret.from_env(name)));
}
```

Sin la clave nadie puede volver a leer los valores, así que guarda una copia en un lugar seguro. No la guardes junto a los datos.

Para reemplazar una clave, cifra con la nueva y conserva la antigua hasta que todos los valores hayan cambiado:

```vela
fn open(current: CryptoKey, previous: CryptoKey, sealed: Text, context: Text) -> Text? {
    let opened = crypto.decrypt(current, sealed, context);
    if opened.has_value {
        return opened;
    }
    return crypto.decrypt(previous, sealed, context);
}
```

### El contexto {#context}

El contexto dice qué es el valor, por ejemplo `account.phone:ana@example.com`. No es secreto y no está dentro del texto cifrado. `decrypt` necesita el mismo.

Sin él, una persona que puede escribir en la base de datos podría copiar el valor cifrado de una fila en otra, y el programa lo abriría. Pon en el contexto el nombre del campo y la clave de su fila. Usa valores que no cambien, porque un contexto nuevo obliga a cifrar otra vez.

### Límites {#limits}

- Usa una clave para un máximo de 2^32 cifrados, unos 4000 millones. Cada uno tiene un nonce aleatorio de 12 bytes, y a partir de ese número un nonce repetido deja de ser suficientemente improbable. [NIST SP 800-38D](https://csrc.nist.gov/pubs/sp/800/38/d/final) fija este límite.
- El tamaño del texto cifrado muestra el tamaño del original.
- El mismo texto da un resultado distinto cada vez, así que una base de datos no puede buscar ni comparar columnas cifradas.
- El valor completo está en memoria. Estas funciones no son para archivos muy grandes.
- AES-GCM no existe en el navegador. Ahí, y en cualquier otro sistema que no lo tenga, estas funciones lanzan `VelaIoException`: `This system has no AES-GCM, so this program cannot encrypt or decrypt here.`

### El formato {#format}

El formato no cambiará, para que una versión posterior de Vela, u otro lenguaje, pueda leer los valores. Los bytes de `encrypt_bytes` son:

| Bytes | Contenido |
| --- | --- |
| 1 | Versión, siempre `01` |
| 12 | Nonce aleatorio |
| Tantos como el original | Texto cifrado con AES-256-GCM |
| 16 | Etiqueta de autenticación |

Los datos adicionales de AES-GCM son el byte `01` seguido de los bytes UTF-8 del contexto. `encrypt` escribe estos bytes como Base64url sin relleno. El resultado tiene 29 bytes más que el original.

Usa este ejemplo para comprobar otra implementación:

| Parte | Valor |
| --- | --- |
| Clave, en Base64 | `AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=` |
| Contexto | `orders.card` |
| Texto | `Ana paga 250 €` |
| Cifrado | `AaChoqOkpaanqKmqq6d2HQ01qmXeQley4yeYQnL7Z5Wywcr5jTefNV5r7deK` |

## Secretos {#secrets}

Un `Secret` contiene una contraseña, un token o la clave de otro servicio. `print`, `$"{...}"`, el texto de un registro, un log y JSON escriben `***` en lugar de su valor.

| Función | Resultado |
| --- | --- |
| `secret.from_env(name)` | El valor de una variable de entorno |
| `secret.from_file(path)` | El texto de un archivo, sin el salto de línea del final. Docker y Kubernetes entregan así los secretos |
| `secret.of(text)` | Un secreto a partir de un texto que el programa ya tiene |
| `secret.reveal(value)` | El texto. Llámala solo donde se usa el valor |
| `secret.bytes(value)` | Los bytes UTF-8, para una firma |

Una variable que falta o que está vacía lanza `VelaIoException`, así que lee los secretos al iniciar el programa. El mensaje tiene el nombre de la variable y nunca un valor.

- `json.deserialize` puede leer un `Secret`. `json.serialize` escribe `"***"`, así que un programa que lee un archivo de configuración y lo vuelve a escribir pierde el secreto.
- Un `Secret` no es una columna de una base de datos ni la clave de un mapa.
- El texto de `reveal` es un `Text` normal. Nada lo oculta después.
- El valor permanece en la memoria del programa. Vela no promete borrarlo, así que un volcado de memoria puede contenerlo.

## Firmas {#signatures}

Un servicio que llama a tu programa suele firmar el cuerpo con HMAC-SHA-256 y enviar el resultado como texto hexadecimal. `crypto.verify_hmac_sha256(key, body, expected)` lo compara en tiempo constante y acepta mayúsculas y minúsculas. Dale los bytes exactos que llegaron, antes de leerlos como JSON.

`crypto.constant_time_equals` compara dos textos de forma exacta. Es correcta para un token, pero no para un resumen: `crypto.hmac_sha256` escribe minúsculas y `bytes.hex` escribe mayúsculas, así que dos resúmenes iguales pueden ser textos distintos. Usa `verify_hmac_sha256` para ellos.

Una clave vacía lanza `VelaFormatException`, porque cualquiera puede firmar con ella.

## Valores aleatorios {#random}

| Función | Uso |
| --- | --- |
| `crypto.random_token()` | Una sesión, una invitación o un enlace para cambiar la contraseña. Tiene 256 bits en 43 caracteres que una URL acepta |
| `crypto.random_bytes(count)` | Bytes para otro protocolo, hasta 1 048 576 |
| `crypto.random_hex(count)` | Lo mismo como texto hexadecimal |

Guarda el resumen SHA-256 de un token, no el token. Así, una persona que lee la base de datos no puede usarlo. Un resumen rápido basta aquí porque un token aleatorio no se puede adivinar. No basta para una contraseña.

No uses `vela.core.random` para nada de esto. Sus números se pueden predecir.
