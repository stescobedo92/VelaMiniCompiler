---
title: Proteger una API
description: Decide quién puede llamar a cada ruta con roles, políticas y tokens, y cambia las claves de firma sin reiniciar.
---

# Proteger una API

Un servidor con claves JWT responde 401 a toda petición sin un token válido. Después, cada ruta de un controlador indica quién más puede llamarla. También puedes entregar tokens desde tu propio inicio de sesión y cambiar las claves mientras el servidor funciona.

::: info Desde Vela 0.8.0
`@policy`, `@anonymous` y las funciones de esta página necesitan Vela 0.8.0 o posterior. La versión 0.7.0 admite `http.use_jwt` con un único secreto fijo y `@role`.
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

Estos atributos pertenecen a los controladores. Las rutas añadidas con `http.route` y Swagger necesitan un token válido cuando el servidor tiene claves. `/health/live` y `/health/ready` responden sin token, porque un balanceador de carga no tiene ninguno. Solo devuelven un estado.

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

También sirven los tokens de otro programa. Necesitan el algoritmo HS256, el mismo emisor y la misma audiencia, y una fecha de caducidad. Si una ruta exige un rol, también lo necesitan en el dato `role`. Si ese programa firma con RS256 o ES256, [usa sus claves públicas](#public-keys).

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

## Aceptar tokens firmados con RS256 o ES256 {#public-keys}

Con HS256, un servidor que puede comprobar un token también puede crearlo. Con RS256 o ES256, el programa que firma guarda una clave privada y tu servidor solo tiene la pública. Úsalos cuando otro programa se encarga del inicio de sesión o cuando varios servicios aceptan los mismos tokens.

::: info Después de Vela 0.14.0
`http.use_jwt_public_keys` necesita una versión posterior a la 0.14.0.
:::

```vela
include vela.core.http as http;
include vela.core.io as io;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 8080);
    http.use_jwt_public_keys(server, "https://login.example", "invoices-api", fn() -> Text {
        return io.read_text("keys.txt");
    });
    http.route(server, "GET", "/me", fn(req: HttpRequest) -> HttpResponse {
        return http.response(200, req.subject);
    });
    return http.run(server);
}
```

La función devuelve un `id:algoritmo:clave` en cada línea. El id es el `kid` de los tokens.

```text
2027-01:ES256:<clave pública en Base64, en una sola línea>
2026-12:RS256:<la clave pública anterior>
```

Obtén la tercera parte de una clave privada o de un archivo que empieza por `BEGIN PUBLIC KEY`:

```sh
openssl pkey -in private.pem -pubout -outform DER | openssl base64 -A
openssl pkey -pubin -in public.pem -outform DER | openssl base64 -A
```

| Algoritmo | Clave |
| --- | --- |
| `RS256` | RSA de 2048 a 4096 bits |
| `ES256` | La curva P-256 |

- Cada clave acepta solo el algoritmo de su línea. Un token cuya cabecera indica otro recibe 401, también con `none` o `HS256`. Lo mismo ocurre con un token que lleva la cabecera `crit`, porque el servidor no conoce ninguna cabecera crítica.
- Un token necesita el emisor y la audiencia del servidor, y una fecha de caducidad. Si una ruta exige un rol, el token también lo necesita en el dato `role`. Un token sin `kid` se comprueba con todas las claves de su algoritmo y tarda más, así que es mejor que lo lleve.
- Usa una audiencia que el otro programa escriba solo en los tokens para esta API. El servidor no mira la cabecera `typ`, así que también sirve otro tipo de token con la misma audiencia.
- El servidor vuelve a leer las claves [igual que los secretos](#keys). Para cambiar una clave, añade la nueva y comprueba que todos los servidores aceptan un token firmado con ella, lo que puede tardar un minuto. Solo entonces deja que el otro programa firme con ella. Quita la anterior cuando hayan caducado sus tokens.
- `http.issue_token` falla en este servidor, porque no tiene clave privada.
- Solo alguien de confianza debería poder cambiar el archivo. Una clave pública no es un secreto, pero quien añade una puede firmar tokens.

## Limitar las peticiones de cada cliente {#limits}

```vela
http.rate_limit(server, 300, 60);
http.rate_limit(server, 5, 60, "/api/login");
```

La primera línea permite 300 peticiones por minuto a cada cliente en todo el servidor. La segunda permite 5 en `/api/login` y en las rutas que están debajo, lo que frena a quien prueba contraseñas. Una petición cuenta en todos los límites que incluyen su ruta.

Un cliente es una dirección IPv4 o una red IPv6 de 64 bits, que es lo que recibe una casa o una empresa. El que supera el límite recibe 429, `{"error":"too_many_requests"}` y la cabecera `Retry-After` con los segundos que debe esperar como máximo. Las cuentas están en la memoria del proceso: con dos servidores, cada uno aplica su propio límite.

## Funcionar detrás de un proxy {#proxy}

Detrás de nginx o de un balanceador, todas las peticiones llegan desde la dirección del proxy, y todos los clientes comparten un solo límite. Indica cuál es el proxy:

```vela
http.trust_proxy(server, "10.0.0.1");
```

El servidor lee entonces la dirección y el protocolo del cliente de `X-Forwarded-For` y `X-Forwarded-Proto`, solo si la petición llega desde esa dirección. Los ignora en las demás, porque cualquiera puede escribirlos. Usa una red, como `172.18.0.0/16`, cuando la dirección del proxy cambia, y comprueba que ningún cliente está en ella. Si hay varios proxies en cadena, llama a la función una vez por cada uno. El proxy debe añadir la dirección a la cabecera, como hace `proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;` en nginx.

## Proteger a los navegadores {#browser-headers}

Todas las respuestas llevan `X-Content-Type-Options: nosniff`. `http.use_security_headers(server)` añade las siguientes:

| Cabecera | Efecto |
| --- | --- |
| `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'` | Una respuesta no puede cargar scripts ni aparecer dentro de otra página |
| `Referrer-Policy: no-referrer` | El navegador no envía la dirección de la página a otros sitios |
| `Strict-Transport-Security: max-age=31536000` | Solo con HTTPS: el navegador no vuelve a usar HTTP con ese dominio durante un año |

Una ruta que devuelve una página elige su política con `http.with_header(response, "Content-Security-Policy", "default-src 'self'")`. Swagger ya tiene la suya. Llama a la función cuando todo el dominio funcione con HTTPS, porque un navegador no olvida la última cabecera hasta que termina el año.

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
