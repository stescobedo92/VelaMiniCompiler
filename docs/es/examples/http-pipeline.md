---
title: "Controladores y políticas de petición"
description: "Prueba una cadena de middleware, comprueba la disponibilidad y consulta un endpoint autenticado con dos configuraciones de servidor."
---

# Controladores y políticas de petición

Usa el [código de 0.12.0](./#setup). El mismo archivo contiene **dos servidores**. `vela test` inicia una API temporal en un puerto libre. `vela run` inicia otro servidor en `8093` con un perfil protegido por JWT.

## Seguir una petición por los filtros {#filters}

~~~sh
vela test examples/integration/web-pipeline.vela
~~~

<<< @/../examples/integration/web-pipeline.vela

| Petición en `pipeline` | Resultado | Motivo |
| --- | --- | --- |
| `GET /api/items/0` | `403` | El filtro síncrono responde antes de llegar al controlador. |
| `GET /api/items/1` | `403` | El filtro asíncrono rechaza esta ruta. |
| `GET /api/items/22` | `200` | El controlador lee el parámetro de ruta y devuelve `22`. |
| `GET /health/ready` | `204` | La función de disponibilidad devuelve verdadero. |

Añade esta aserción al final de `pipeline` antes de la llave de cierre y repite la prueba. Cubre el caso en que `find` no recibe un entero.

~~~vela
assert http.request_get_detailed(url + "/api/items/abc", "", 5000).status == 400;
~~~

## Iniciar el endpoint de administración {#access}

Para una prueba local de rechazo, abre una sesión nueva de PowerShell 7 y genera una clave temporal. Este servidor escucha en la interfaz local. Detenlo con Ctrl+C.

~~~powershell
$env:VELA_JWT_SECRET = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
try {
  vela run examples/integration/web-pipeline.vela
} finally {
  Remove-Item Env:VELA_JWT_SECRET
}
~~~

Consulta el estado HTTP desde otra terminal.

~~~powershell
$response = Invoke-WebRequest http://127.0.0.1:8093/private/profile -SkipHttpErrorCheck
$response.StatusCode
~~~

Sin token se espera `401`. Para una integración autenticada configura el mismo secreto en un emisor de pruebas de confianza y en el servidor. El ejemplo espera HS256, emisor `vela-demo`, audiencia `admin-api` y un token vigente. Un usuario con token válido sin el rol `admin` recibe `403`. Un administrador válido recibe `200` y `{"ok":true}`. Las pruebas siguientes generan sus propias credenciales y cubren ambos resultados.

## Probar CORS, límites, TLS y WebSockets {#transport}

~~~sh
dotnet test tests/Vela.Http.Runtime.Tests/Vela.Http.Runtime.Tests.csproj -c Release --filter FullyQualifiedName~PipelineTests
~~~

Las [cinco pruebas de transporte](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.12.0/tests/Vela.Http.Runtime.Tests/PipelineTests.cs) cubren el arranque sin política de autenticación, roles Bearer, preflight CORS y límites de peticiones, mensajes WebSocket fragmentados y un servidor HTTPS con certificado propio.

- `allow_origin` espera un origen exacto. El ejemplo permite `https://client.example`. El límite es de 10 peticiones por IP remota en una ventana de 60 segundos. Las solicitudes adicionales reciben `429`.
- El servidor de pruebas asigna `/chat` a un manejador de texto que responde con `ack:` seguido del mensaje. El servidor administrativo registra solo el controlador protegido.
- Configura `http.use_tls(server, pfxPath, password)` antes de iniciar un servidor TLS. Mantén las credenciales del certificado fuera del código. Revisa las [comprobaciones de despliegue](../overview/produccion) y la [aplicación REST completa](../overview/tareas) antes de publicar.
