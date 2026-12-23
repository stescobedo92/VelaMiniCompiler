---
title: Proteger una API
description: Decide quién puede llamar a cada ruta con roles, políticas y tokens, y cambia las claves de firma sin reiniciar.
---

# Proteger una API

Un servidor con claves JWT responde 401 a toda petición sin un token válido. Después, cada ruta de un controlador indica quién más puede llamarla. También puedes entregar tokens desde tu propio inicio de sesión y cambiar las claves mientras el servidor funciona.

::: info Después de Vela 0.7.0
`@policy`, `@anonymous` y las funciones de esta página necesitan una CLI compilada desde el código actual. La versión 0.7.0 admite `http.use_jwt` con un único secreto fijo y `@role`.
:::

## Ejecutar una API completa {#start}

El paquete `examples/packages/invoices-api` permite que cada cliente lea sus facturas y que contabilidad lea todas.

::: code-group

<<< @/../examples/packages/invoices-api/src/web/controller.vela [controller.vela]

<<< @/../examples/packages/invoices-api/src/main.vela [main.vela]

<<< @/../examples/packages/invoices-api/src/domain/invoices.vela [invoices.vela]

<<< @/../examples/packages/invoices-api/tests/access.vela [tests/access.vela]

:::

Ejecuta las pruebas, crea una clave e inicia el servidor desde la carpeta del paquete.

```sh
cd examples/packages/invoices-api
vela test .
vela run . --quiet -- rotate first
vela run .
```

En otra terminal, en la misma carpeta, pide un token para la clienta `ada` y lee dos facturas.

::: code-group

```powershell [PowerShell]
$token = vela run . --quiet -- token ada
$headers = @{ Authorization = "Bearer $token" }
Invoke-WebRequest http://127.0.0.1:8084/invoices/1 -Headers $headers -SkipHttpErrorCheck
Invoke-WebRequest http://127.0.0.1:8084/invoices/2 -Headers $headers -SkipHttpErrorCheck
```

```sh [sh]
token=$(vela run . --quiet -- token ada)
curl -i -H "Authorization: Bearer $token" http://127.0.0.1:8084/invoices/1
curl -i -H "Authorization: Bearer $token" http://127.0.0.1:8084/invoices/2
```

:::

La primera respuesta es 200 con la factura. La segunda es 403, porque esa factura es de otro cliente. Con `token linus accountant` ambas son 200.

## Elegir quién puede llamar a una ruta {#access}

| Atributos del método | Quién recibe respuesta |
| --- | --- |
| Ninguno | Cualquiera con un token válido |
| `@role("accountant")` | Usuarios con ese rol |
| `@policy(can_read)` | Usuarios para los que `can_read` devuelve `true` |
| `@role("accountant") @policy(can_read, is_open)` | Usuarios con el rol, cuando todas las políticas devuelven `true` |
| `@anonymous` | Cualquiera, también sin token |

Una petición sin un token válido recibe 401, y un usuario sin permiso recibe 403. El servidor no se inicia si una ruta tiene un rol o una política y no hay claves configuradas.

Estos atributos pertenecen a los controladores. Las rutas añadidas con `http.route`, las comprobaciones de estado y Swagger necesitan un token válido cuando el servidor tiene claves. Para una comprobación de estado sin token, usa otro servidor en otro puerto.

## Escribir una política {#policies}

Una política es un método del mismo controlador que recibe la petición y devuelve `Bool`. Puede usar los servicios del controlador y puede ser `async`. El compilador informa de `VEL3026` si el nombre no es un método de esa forma o si el método es privado.

| Expresión | Valor |
| --- | --- |
| `req.subject` | El usuario del token |
| `http.has_role(req, "accountant")` | Si el token tiene el rol |
| `http.claim(req, "company")` | Otro dato del token, o un texto vacío |
| `http.param(req, "id")` | El recurso de la ruta |

Las políticas se ejecutan después de los [filtros](../examples/http-pipeline#filters) y antes del método. Si una política termina con una excepción, la petición recibe 500 y el método no se ejecuta.

Da la misma respuesta para un recurso que no existe y para uno de otro usuario, como hace `can_read`. De lo contrario, un extraño puede averiguar cuáles existen.

## Entregar tokens {#tokens}

```vela
let roles = Vector<Text>();
roles.append("accountant");
let claims = HashMap<Text, Text>();
claims.set("company", "vela");
let token = http.issue_token(server, "ada", roles, 15, claims);
```

Llama a `http.issue_token` en una ruta `@anonymous` después de comprobar la contraseña del usuario. El número es la duración en minutos, hasta 30 días. Los datos adicionales son opcionales.

- Quien tiene el token puede leer sus datos. No guardes secretos en ellos.
- Un token no se puede anular por separado. Usa una duración corta y comprueba en una política lo que pueda cambiar antes, como una cuenta bloqueada.

También sirven los tokens de otro programa. Necesitan el algoritmo HS256, el mismo emisor y la misma audiencia, una fecha de caducidad y los roles en el dato `role`.

## Cambiar las claves {#keys}

`http.use_jwt_keys(server, issuer, audience, read)` recibe una función que devuelve un `id:secreto` en cada línea. La primera clave firma los tokens nuevos y todas comprueban los que llegan.

```text
2027-01:<secreto aleatorio de al menos 32 bytes>
2026-12:<el secreto anterior>
```

1. Escribe la clave nueva en la primera línea y conserva la anterior debajo.
2. Espera a que caduquen los tokens de la clave anterior.
3. Quita la clave anterior.

En el ejemplo, `vela run . --quiet -- rotate second` hace el primer paso. La siguiente rotación quita la clave más antigua, así que deja entre dos rotaciones más tiempo del que dura un token.

El servidor vuelve a leer las claves cada minuto. También las lee cuando un token nombra una clave que no conoce, como máximo una vez cada diez segundos, así que varios servidores pueden compartir las claves. Una clave retirada puede funcionar un minuto más.

Si las claves no se pueden leer o una línea no es válida, el servidor usa las anteriores durante una hora como máximo y escribe un aviso sin los secretos. Una clave que has quitado o cambiado deja de funcionar igualmente, así que un texto vacío rechaza todos los tokens. Al iniciar, el mismo problema detiene el programa.

- Solo el usuario del servidor debería poder leer el archivo. No lo añadas al repositorio.
- Sustituye el archivo en un solo paso, como hace el ejemplo. Un servidor que lea medio archivo podría tomar un secreto incompleto.
- La función también puede consultar un gestor de secretos. Las peticiones la esperan, así que debe responder rápido.

## Detener el trabajo que nadie espera {#cancellation}

`req.cancellation` se cancela cuando el cliente cierra la conexión. Pásala a las operaciones que esperan, como `concurrent.sleep_async(1, req.cancellation)`, o compruébala en un bucle largo con `concurrent.is_cancelled(req.cancellation)`.

`http.stop` no acepta más peticiones y deja terminar las actuales.

## Probar con carga {#load}

Una prueba mantiene ocupados 24 clientes mientras las claves cambian cada 100 ms y otros clientes se van antes de su respuesta. Comprueba cada respuesta, que las peticiones abandonadas se detienen y que la memoria no crece. Dura cinco segundos, o más si lo indicas.

::: code-group

```powershell [PowerShell]
$env:VELA_LOAD_SECONDS = "180"
dotnet test tests/Vela.Http.Runtime.Tests -c Release --filter LoadTests
Remove-Item Env:VELA_LOAD_SECONDS
```

```sh [sh]
VELA_LOAD_SECONDS=180 dotnet test tests/Vela.Http.Runtime.Tests -c Release --filter LoadTests
```

:::

Los clientes y el servidor comparten un equipo, así que la prueba encuentra errores y no mide la capacidad. Mide tu propia API en su servidor antes de publicarla.
