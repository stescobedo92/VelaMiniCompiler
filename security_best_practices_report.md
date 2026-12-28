# Auditoría de seguridad — VelaMiniCompiler

- **Fecha:** 2026-12-20
- **Alcance:** commit `268aa347bbe0af14d8afd1e21f23a10db2beb334` (rama `feat/vela-0.5-features`).
- **Método:** revisión manual de código (red, paquetes/registry, runtime, compilador,
  LSP/DAP y CLI), `dotnet list package --vulnerable --include-transitive`, búsqueda de
  secretos versionados y sondas locales contra el registry real.
- **Escala:** Alta / Media / Baja / Informativa, valorada en el contexto de una
  herramienta local de compilación cuyos componentes de red (registry y servidor HTTP)
  pueden exponerse fuera de la máquina del desarrollador.

## Resumen ejecutivo

Se encontraron **11 incidencias: 2 altas, 3 medias, 5 bajas y 1 informativa**. La más
grave es que el servidor de registry acepta publicar y **sobrescribir cualquier paquete
sin autenticación** (SEC-01, confirmado con una sonda real), lo que lo convierte en un
vector de compromiso de cadena de suministro si escucha más allá de `localhost`.
Le sigue una vulnerabilidad alta conocida en la librería nativa de SQLite (SEC-02).
El resto son endurecimientos: fuga potencial de credenciales del registry, confianza
TOFU silenciosa en el primer uso de TUF, ausencia de API SQL parametrizada y límites
de recursos incompletos en el cliente HTTP, el DAP y el canal del depurador.

Controles que ya están bien resueltos y se verificaron: extracción de paquetes con
protección anti zip-slip y anti zip-bomb (límites declarados y reales), verificación
TUF de firmas/hashes al restaurar, ejecución de procesos sin shell y con límites de
tiempo/salida, ausencia de desactivación de validación TLS, ausencia de secretos
versionados según patrones habituales, CI con acciones fijadas por SHA y permisos
`contents: read`, y un códec ABI v3 con decodificación acotada.

## Severidad alta

### SEC-01 — El registry permite publicar y sobrescribir paquetes sin autenticación

- **Evidencia:** `src/Vela.Registry.Server/Program.cs:97-118` mapea
  `POST /packages/{name}/{version}` sin leer ninguna credencial y escribe el cuerpo
  con `File.Create` (líneas 107-109), que truncar y reemplaza la versión existente.
  El cliente sí exige y envía la clave (`X-Vela-ApiKey`,
  `src/Vela.Backend/VelaPackagePublishing.cs:345-349`), pero el servidor la ignora.
- **Confirmación (sonda, 2026-12-20):** sin cabecera alguna, el primer `POST`
  devolvió `201`, un segundo `POST` con otro cuerpo también devolvió `201`, y el
  `GET` posterior sirvió el segundo cuerpo (`REPLACED-BY-ATTACKER`). El servidor
  tampoco valida que el cuerpo sea un `.vlpkg` válido ni que su manifiesto coincida
  con `{name}/{version}`, y no impone límite propio de tamaño ni de frecuencia.
- **Impacto:** cualquiera que alcance el puerto puede suplantar cualquier paquete,
  incluidas versiones ya publicadas, rompiendo la inmutabilidad esperada de un
  registro. Los consumidores con TUF obligatorio rechazarían un archivo cuyo hash
  no coincida con `targets.json`, pero quedan expuestos los consumidores sin TUF,
  los flujos `file://`/locales y la integridad/disponibilidad del propio registry.
- **Recomendación:** exigir la API key (comparación en tiempo constante) antes de
  leer el cuerpo, responder `409` si la versión ya existe, limitar el tamaño de
  subida (alineado con los 32 MiB del cliente) y validar el manifiesto del
  archivo contra la ruta antes de persistirlo. Documentar que, hasta entonces,
  el servidor solo debe escuchar en loopback o tras un proxy autenticado.

### SEC-02 — Dependencia nativa de SQLite con vulnerabilidad alta conocida

- **Evidencia:** `dotnet list package --vulnerable --include-transitive` reporta
  `SQLitePCLRaw.lib.e_sqlite3 2.1.11` (vía `Microsoft.Data.Sqlite 10.0.9`) en
  `Vela.Sqlite.Runtime`, `Vela.Backend` y sus tests:
  [GHSA-2m69-gcr7-jv3q](https://github.com/advisories/GHSA-2m69-gcr7-jv3q)
  (CVE-2026-11880, CVSS 8.7; corrupción de memoria en SQLite hasta 3.53.1).
- **Impacto:** una base de datos o consulta maliciosa procesada por una app Vela
  con `vela.core.sqlite` puede corromper memoria del proceso.
- **Recomendación:** subir a una versión con SQLite 3.53.2 o posterior
  (`Microsoft.Data.Sqlite` que la incluya o referencia directa corregida de
  `SQLitePCLRaw.lib.e_sqlite3`) y repetir el escaneo.

## Severidad media

### SEC-03 — `Tmds.DBus.Protocol 0.21.2` marcado alto por el asesor de GitHub

- **Evidencia:** el escaneo reporta
  [GHSA-xrw6-gwf8-vvr9](https://github.com/advisories/GHSA-xrw6-gwf8-vvr9) en
  `Vela.Ui.Runtime` y proyectos que lo arrastran, vía Avalonia 12.0.5. A la fecha
  el aviso no detalla vector ni versión corregida.
- **Impacto:** acotado a las rutas D-Bus de las apps GUI en Linux; sin vector
  publicado no puede precisarse más. Se clasifica media por contexto (el escáner
  la marca alta).
- **Recomendación:** seguir el aviso y actualizar Avalonia o fijar una versión
  corregida de `Tmds.DBus.Protocol` en cuanto exista.

### SEC-04 — Credenciales del registry en texto plano y enviables por HTTP

- **Evidencia:** las API keys se guardan en JSON sin cifrar
  (`src/Vela.Backend/VelaPackagePublishing.cs:245-278`); en Unix el archivo nace
  `0600` de forma atómica (correcto), pero en Windows se escribe con
  `File.WriteAllText` (líneas 250-254) sin ACL explícita ni DPAPI. Además,
  `PushAsync` no exige `https` para el endpoint de publicación (resolución en
  líneas 331-349 y cabecera `X-Vela-ApiKey` en 345), así que la clave puede viajar
  en claro si la fuente o su service index usan `http`. La clave también puede
  pasarse con `--api-key`, visible en historial de shell y lista de procesos.
- **Impacto:** robo de la clave de publicación por lectura local del archivo o por
  interceptación de red.
- **Recomendación:** cifrar en reposo en Windows (DPAPI de usuario) o restringir
  la ACL al propietario; rechazar endpoints `http` no-loopback para push (o
  exigir un opt-in explícito); preferir variable de entorno/archivo frente a
  `--api-key` en la línea de comandos.

### SEC-05 — Anclaje TUF en primer uso (TOFU) silencioso, también sobre HTTP

- **Evidencia:** si no hay raíz explícita ni registro previo, el cliente descarga
  `root.json` de la propia fuente y lo fija como ancla sin mostrar su huella ni
  pedir confirmación (`src/Vela.Packages/VelaRestoreClient.cs:435-466`), y el
  esquema `http` está permitido (`:116`, con TUF obligatorio salvo
  `AllowUnsignedHttp`).
- **Impacto:** un atacante de red en el primer contacto (sobre todo con una fuente
  `http`) puede servir su propia raíz y quedar fijado como confianza permanente
  para esa fuente; el usuario no tiene señal para detectarlo.
- **Recomendación:** en el primer anclaje, imprimir la huella SHA-256 de la raíz
  y exigir confirmación interactiva o una variable/opt-in explícito; considerar
  exigir `https` para anclar sin raíz explícita. La mitigación actual es fijar
  `VELA_TUF_ROOT` con una raíz obtenida fuera de banda (documentado en
  `src/Vela.Packages/VelaRestoreOptions.cs:21-30`).

### SEC-06 — La API SQL no ofrece parámetros enlazados

- **Evidencia:** la superficie de `vela.core.sqlite`/`vela.core.postgres` es solo
  `execute(db, sql)` y `query(db, sql)` con el texto completo
  (`src/Vela.Backend/CSharpEmitter.CoreModules.cs:49-60`), ejecutado como
  `CommandText` sin parámetros (`src/Vela.Sqlite.Runtime/VelaSqlite.cs:30-41`,
  `src/Vela.Postgres.Runtime/VelaPostgres.cs:29-40`). Las migraciones internas sí
  parametrizan correctamente.
- **Impacto:** cualquier valor dinámico obliga a concatenar SQL en la app, el
  camino directo a inyección SQL si un valor viene de usuarios o de la red.
- **Recomendación:** añadir variantes con parámetros posicionales
  (`execute(db, sql, values)`) enlazadas con parámetros ADO.NET y documentar la
  concatenación como insegura.

## Severidad baja

### SEC-07 — Cliente HTTP sin límite de tamaño de respuesta y streaming sin timeout de lectura

- **Evidencia:** `Send` usa `ResponseContentRead` + `ReadAsStringAsync`
  (`src/Vela.Http.Runtime/VelaHttpClient.cs:94-95`) con el cliente compartido en
  timeout infinito y solo un CTS por tiempo (línea 39); no hay tope de bytes
  (la descompresión automática está activada). En streaming, `ReadText` hace
  lecturas síncronas (`:383`) que no observan el token de timeout guardado
  (`:344`), así que un servidor lento puede bloquear la lectura indefinidamente.
- **Impacto:** un servidor malicioso o comprometido puede agotar memoria
  (incluida amplificación por descompresión) o colgar la app (slowloris).
- **Recomendación:** aceptar un máximo de bytes en las operaciones detalladas,
  contar bytes descomprimidos al leer por streaming y aplicar timeout por
  lectura (lecturas async con token o `ReadTimeout` del socket).

### SEC-08 — Headers sensibles siguen redirects y el servidor filtra mensajes internos

- **Evidencia:** los headers personalizados se adjuntan con
  `TryAddWithoutValidation` y se reenvían en redirects
  (`src/Vela.Http.Runtime/VelaHttpClient.cs:210-222`, handler en `:254-273`;
  .NET solo retira `Authorization` al cambiar de host, no claves tipo
  `X-Api-Key`). En el servidor, los handlers reciben solo el cuerpo (sin
  headers, método ni ruta), por lo que una app hospedada no puede autenticar
  peticiones, y los errores devuelven `ex.Message` al cliente
  (`src/Vela.Http.Runtime/VelaHttpServer.cs:140-148`).
- **Impacto:** fuga de claves a terceros tras un redirect entre hosts y
  divulgación de detalles internos en respuestas 500; APIs sin autenticación
  posible de forma idiomática.
- **Recomendación:** no reenviar headers sensibles al cambiar de host (o
  documentarlo y permitir desactivar redirects por petición, ya posible con
  `maxRedirects: 0`); en el servidor, registrar el detalle y responder un
  mensaje genérico, y exponer metadatos de la petición a los handlers.

### SEC-09 — Framing DAP sin límite de tamaño de cuerpo

- **Evidencia:** `src/Vela.DebugAdapter/DapServer.cs:506-518` reserva
  `new byte[contentLength]` con el valor declarado por el cliente, sin el tope
  que el LSP sí aplica (64 MiB en
  `src/Vela.LanguageServer/LspMessageReader.cs:33-34`). Un `Content-Length`
  gigante o negativo agota memoria o tumba el adaptador.
- **Impacto:** denegación de servicio local por parte de un cliente DAP
  defectuoso o malicioso; el canal es stdio y el cliente es de confianza, de
  ahí la severidad baja.
- **Recomendación:** reutilizar el mismo límite y la lectura con descarte del
  lector LSP.

### SEC-10 — Canal del depurador sin autenticación ni timeouts

- **Evidencia:** el adaptador escucha en loopback con puerto efímero y acepta la
  primera conexión como el programa depurado, sin secreto compartido
  (`src/Vela.DebugAdapter/DapServer.cs:557`, `:581`, `:612`). El programa, a su
  vez, acepta comandos de quien escuche en `VELA_DEBUG_PORT`
  (`src/Vela.Runtime/VelaDebugger.cs:74-98`) y puede bloquearse esperando una
  línea completa o la configuración inicial, sin timeouts.
- **Impacto:** un proceso local puede suplantar a una de las partes para espiar
  ubicaciones de sentencias o pausar el programa depurado. No hay evaluación de
  expresiones ni inspección de variables en v1, lo que acota la confidencialidad
  a rutas/líneas y al PID.
- **Recomendación:** generar un token aleatorio por sesión, pasarlo por una
  variable de entorno y exigirlo en el `hello`; aplicar timeouts de
  conexión/lectura en el hook.

### SEC-11 — La CI no ejecuta los tests del DAP ni escanea vulnerabilidades

- **Evidencia:** `.github/workflows/ci.yml` ejecuta siete proyectos de tests y
  no incluye `tests/Vela.DebugAdapter.Tests`; no hay Dependabot, CodeQL ni
  `dotnet list package --vulnerable` en los flujos (solo `ci.yml`, `docs.yml`,
  `package-smoke.yml` y `release.yml`).
- **Impacto:** regresiones del adaptador y dependencias vulnerables como
  SEC-02/SEC-03 no se detectan automáticamente.
- **Recomendación:** añadir el proyecto a la matriz (net10.0, Ubuntu/Windows),
  un job de escaneo de paquetes vulnerables y Dependabot para NuGet y acciones.

## Informativa

### SEC-12 — `global.json` con `rollForward: latestMajor`

- **Evidencia:** `global.json:4` permite compilar con cualquier SDK mayor
  futuro en vez del 10.0.201 fijado.
- **Impacto:** menor reproducibilidad de la cadena de construcción; un SDK
  futuro con cambios incompatibles o comprometido entraría sin fricción.
- **Recomendación:** volver a `latestFeature` en CI/release una vez que el SDK
  10.0.201 esté instalado en las máquinas de desarrollo, o fijar el SDK por
  `actions/setup-dotnet` (la CI ya instala el 10.0.x).

## Sin hallazgos (verificado)

- Extracción `.vlpkg` protegida contra zip-slip y zip-bomb, con límites de
  entradas y de bytes declarados/reales
  (`src/Vela.Packages/VelaDependencyArchive.cs:66-190`).
- Restauración remota con topes de descarga (128 KiB de índices, 8 MiB de
  manifiestos, 64 MiB de paquetes) y verificación TUF/hash antes de instalar
  (`src/Vela.Packages/VelaRestoreClient.cs:34-90`, `:540-638`).
- Ejecución de procesos sin shell, con `ArgumentList`, timeout y captura
  acotada (`src/Vela.Runtime/VelaSystem.cs:108-166`) y compilaciones `dotnet`
  igualmente sin shell (`src/Vela.Backend/VelaBuildService.cs:847-877`).
- Sin desactivación de validación TLS en todo `src/`; sin secretos versionados
  según patrones comunes (claves privadas, tokens de GitHub, `AKIA…`,
  asignaciones de contraseñas/API keys).
- CI con acciones fijadas por SHA completo y `permissions: contents: read` por
  defecto (`.github/workflows/ci.yml`).
- Códec ABI v3 con lectura acotada y rechazo de cargas truncadas o con bytes
  sobrantes (`src/Vela.Runtime/Interop/VelaAbiCodec.cs`), verificado además con
  una llamada nativa real que devolvió el valor esperado.

## Estado de corrección (2026-12-20)

Las 12 incidencias están corregidas:

- **SEC-01:** publicar exige `X-Vela-ApiKey` válida (comparación en tiempo
  constante) contra `Registry:ApiKey`; sin clave configurada el endpoint
  responde 503. Las versiones publicadas son inmutables (409; sobrescritura
  solo con `Registry:AllowOverwrite`), la subida se limita a 32 MiB con
  conteo en streaming y el archivo debe desempaquetarse de forma segura con
  un manifiesto coincidente con la ruta.
- **SEC-02:** `SQLitePCLRaw.lib.e_sqlite3` fijado en 2.1.14 (SQLite ≥ 3.50.2);
  un test verifica en tiempo de ejecución que `sqlite_version()` ≥ 3.50.2.
- **SEC-03:** `Tmds.DBus.Protocol` fijado en 0.21.3 (backport de la corrección).
  Se eliminaron las supresiones `NU1903`/`NuGetAudit=false`.
- **SEC-04:** credenciales cifradas con DPAPI (usuario actual) en Windows, con
  migración automática de entradas en texto plano; escritura atómica también
  en Windows; `push` y la resolución del endpoint exigen HTTPS salvo loopback.
- **SEC-05:** el primer anclaje TUF nunca ocurre sobre HTTP plano no-loopback
  (opt-in explícito `VELA_ALLOW_INSECURE_TOFU=1`); nuevo callback
  `OnTrustAnchored` para notificar el primer anclaje con su huella.
- **SEC-06:** nuevas `execute_params`/`query_params` (SQLite y Postgres) que
  enlazan `$1…$n` desde `List<Text>`; un test demuestra que una carga de
  inyección se almacena como dato.
- **SEC-07:** respuestas buffered limitadas a 32 MiB contando bytes reales;
  cada lectura en streaming tiene timeout propio (un cuerpo detenido ya no
  bloquea indefinidamente).
- **SEC-08:** redirecciones manuales que retiran cabeceras de credenciales al
  cambiar de origen o degradar https→http (con tests de ambos casos); el
  servidor devuelve `internal_error` genérico, 413 para cuerpos excesivos y
  ofrece rutas `*_with_headers` para autenticar en el handler.
- **SEC-09:** el framing DAP rechaza cuerpos > 16 MiB antes de asignar memoria
  y un `Content-Length` inválido ya no escapa como excepción no controlada.
- **SEC-10:** el canal del depurador exige el token de sesión
  `VELA_DEBUG_TOKEN` en el saludo (tiempo constante, 10 s de límite) y el hook
  limita conexión (5 s) y saludo (10 s); conexiones sin token se cierran sin
  afectar a la espera del depurado legítimo.
- **SEC-11:** la CI ejecuta `Vela.DebugAdapter.Tests`, un gate de paquetes
  vulnerables sobre la solución, CodeQL (`codeql.yml`, acciones fijadas por
  SHA) y Dependabot (NuGet + acciones). `Directory.Build.props` activa
  `NuGetAuditMode=all` con NU190x como errores.
- **SEC-12:** `global.json` pasa a `rollForward: latestFeature` con el SDK
  10.0.201 fijado; la CI ya lo instala vía `actions/setup-dotnet`. Las
  máquinas de desarrollo necesitan un SDK 10.0.x instalado.

Verificación: la solución compila con 0 warnings/errores, el escaneo de
vulnerabilidades de los 25 proyectos sale limpio y la batería de tests por
proyecto pasa (incluye tests nuevos para parámetros SQL, credenciales,
redirecciones, 500 genérico, saludo DAP y framing).

## Fase 2 (2026-12-28)

- **Alcance:** todo el repositorio, desde el commit `d36462b`.
- **Método:** un modelo de amenazas por componente ([design/security](design/security/README.md)), lectura del código, programas y
  peticiones que reproducen cada fallo, fuzzing de los siete lectores de datos ajenos y la tabla de OWASP ASVS 5.0.0 para el
  servidor de paquetes. Quien revisó cada arreglo no lo había escrito.
- **Escala:** CVSS 4.0. Alta desde 7,0, Media desde 4,0 y Baja por debajo. Informativa es una mejora sin un fallo que se pueda aprovechar.
- **Sin auditoría externa:** esta revisión es del propio proyecto. Ninguna empresa independiente ha revisado Vela.

Se encontraron **48 incidencias** y ninguna crítica. En `master` no queda abierta ninguna alta.

| Gravedad | Encontradas | Corregidas en `master` |
| --- | --- | --- |
| Alta | 7 | 7 |
| Media | 24 | 23 |
| Baja | 12 | 11 |
| Informativa | 5 | 5 |

La versión 0.14.0 es anterior a estos arreglos, que llegan con la siguiente. Por eso el detalle de cada incidencia, con su CWE, su
categoría de OWASP, su arreglo y su prueba, se publica aquí con esa versión, como dice [SECURITY.md](SECURITY.md).

Los identificadores que usan los modelos de amenazas son de esta revisión: `COMP` es el compilador y sus herramientas, `SUP` la
cadena de suministro, `RT` el runtime, `REG` el servidor de paquetes y `FZ` lo que encontró el fuzzing.

Las comprobaciones automáticas que buscan fallos nuevos en cada pull request y en cada versión están en
[0004-security-gates.md](design/decisions/0004-security-gates.md). Cada una se probó con un defecto puesto a propósito.
