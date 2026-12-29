---
title: "Seguridad del registro propio"
description: "Qué comprueba el servidor de paquetes, qué guarda y qué queda en manos de quien lo administra."
---

# Seguridad del registro propio

`vela-registry` es el servidor de una galería de paquetes. Esta página explica qué comprueba, qué guarda y qué queda bajo tu responsabilidad. Para instalarlo, lee [Ejecutar un registro propio](/es/guides/run-registry).

## Dos protecciones independientes {#trust-model}

- **Las cuentas y las claves de API** deciden quién puede publicar un nombre.
- **Las firmas** permiten que un cliente detecte archivos modificados después de publicarse, ya sea por un proxy, una réplica o alguien con acceso al almacenamiento.

La clave de firma está en el servidor porque este firma cada publicación. Por eso, quien controle el servidor en marcha puede publicar y firmar. La clave raíz sin conexión limita el daño, porque reemplaza la clave de destinos robada y los clientes siguen la rotación. El registro no revisa los paquetes. Confiar en él significa confiar en sus cuentas, así que revisa lo que instalas.

## Configuración {#configuration}

Los ajustes son variables de entorno. Las tres primeras son obligatorias y el servidor no arranca con un valor que no entiende.

| Variable | Predeterminado | Significado |
| --- | --- | --- |
| `Registry__PublicUrl` | | La dirección pública `https`. Todas las URL de la fuente empiezan por ella |
| `Registry__DataPath` | | Base de datos, paquetes y metadatos públicos. Solo el servicio debe escribir aquí |
| `Registry__KeysPath` | | La clave de destinos y las raíces firmadas. El servicio solo las lee |
| `Registry__Name` | `Vela Packages` | El nombre que muestra el sitio |
| `Registry__Registration` | `closed` | `open` permite que cualquiera cree una cuenta |
| `Registry__TrustedProxies` | ninguno | Direcciones o intervalos CIDR cuyas cabeceras `X-Forwarded-*` se aceptan |
| `Registry__AllowedOrigins` | ninguno | Otros orígenes que pueden usar la cookie de sesión, para desarrollo |
| `Registry__AllowInsecureHttp` | `false` | Acepta una dirección `http` que no sea este equipo. Solo para una red aislada |
| `Registry__MaxPackageBytes` | 32 MiB | Tamaño de un archivo, hasta 256 MiB |
| `Registry__MaxExpandedBytes` | 256 MiB | Tamaño de su contenido |
| `Registry__MaxArchiveEntries` | 10 000 | Archivos dentro del paquete |
| `Registry__MaxConcurrentUploads` | 4 | Cargas simultáneas, hasta 64 |
| `Registry__MaxUploadsPerClient` | 2 | De ellas, cuántas admite cada cuenta y cada dirección |
| `Registry__MinUploadBytesPerSecond` | 8192 | Una solicitud más lenta se cierra, tras 5 segundos de gracia |
| `Registry__UploadTimeoutSeconds` | 600 | Cuánto puede durar una carga. Deja un poco más a tu proxy |
| `Registry__MaxVersionsPerDay` | 200 | Versiones que una cuenta puede publicar al día |
| `Registry__MaxNewPackagesPerDay` | 50 | Nombres nuevos que una cuenta puede publicar al día |
| `Registry__MaxBytesPerDay` | 256 MiB | Tamaño de lo que una cuenta puede publicar al día |
| `Registry__MaxAccountBytes` | 1 GiB | Tamaño de todo lo que publicó una cuenta |
| `Registry__MaxTotalBytes` | 20 GiB | Tamaño de todos los paquetes. Elige menos de la mitad de tu disco si también guarda las copias |
| `Registry__MaxSignedListBytes` | 16 MiB | Tamaño de la lista firmada, hasta 30 MiB. Los clientes rechazan una de más de 32 MiB |
| `Registry__ReadRequestsPerMinute` | 1200 | Lecturas por dirección o usuario |
| `Registry__WriteRequestsPerMinute` | 60 | Escrituras por dirección o usuario |
| `Registry__AuthRequestsPerMinute` | 10 | Inicios de sesión, altas y solicitudes parecidas |
| `Registry__TargetsLifetimeDays` | 14 | Validez de una firma. El servidor la renueva a la mitad de este plazo |

Los tamaños se indican en bytes. Incluye solo tu propio proxy en `TrustedProxies`. Cualquiera dentro de ese intervalo puede elegir la dirección que cuentan los límites.

### Límites de una cuenta {#quotas}

Los límites se comprueban en la transacción que publica, por lo que varias cargas simultáneas no pueden superarlos. Los días empiezan a las 00:00 UTC. `vela-registry set-limits` muestra los límites de una cuenta y permite darle otros.

Los límites por cuenta no detienen a quien puede crear muchas cuentas. Con las altas abiertas, solo `MaxTotalBytes` y `MaxSignedListBytes` evitan que los paquetes llenen el disco o sobrecarguen a los clientes. Cada entrada de la lista firmada ocupa entre 140 y 310 bytes según la longitud del nombre, así que en 16 MiB caben al menos 50 000 versiones. Cuando se alcanza uno de los dos, nadie puede publicar hasta que lo aumentes o quites algo. Las importaciones no tienen en cuenta los límites de la cuenta, pero sí estos dos.

Una cuenta puede avisar a la administración una vez de cada paquete, y un aviso nuevo sustituye al anterior. El registro guarda 50 avisos de cada cuenta y 5000 en total, durante 180 días. Ocupan 60 MB como máximo, que `MaxTotalBytes` no cuenta. Cuando hay 5000, un aviso nuevo ocupa el lugar del más antiguo de la cuenta que tiene más, así que unas pocas cuentas no pueden dejar sin sitio a las demás y nadie pierde su único aviso. Una cuenta que tiene casi tantos como esa recibe `registry_full`, y el registro de eventos tiene una advertencia. Una cuenta sin avisos solo lo recibe cuando miles de cuentas tienen uno cada una. En ese caso, cierra las altas y quita esas cuentas con [`disable-account`](#removal), que también borra sus avisos. Un registro que ya tenía más de 5000 antes de este límite los conserva hasta que cumplen 180 días.

## Configurar la publicación {#configure-publication}

Cualquier cuenta puede publicar un nombre que nadie use y pasa a ser su propietaria. Solo quienes son propietarios pueden publicar más versiones, ocultarlas, marcarlas como obsoletas o invitar a otras personas. La administración puede reservar un prefijo, como `acme`, para una cuenta. Desde entonces solo esa cuenta puede crear nombres que empiecen por `acme.`, que aparecen como verificados.

Un nombre nuevo no puede diferir de otro solo en los separadores. Con `acme.http-client` publicado, nadie puede crear `acme-http-client` ni `acme_http.client`. Por el mismo motivo, un prefijo reservado cubre también `acme-` y `acme_`. Quien tiene un prefijo puede usar cualquier nombre por debajo de él, aunque se parezca a otro más antiguo. Los paquetes que ya existen no cambian, e `import` acepta cualquier nombre. Un nombre sin los separadores, como `acmehttpclient`, es otro nombre.

Una clave de API tiene un nombre, una fecha de caducidad de un año como máximo, un patrón de nombres de paquete y uno o varios permisos.

| Permiso | Autoriza |
| --- | --- |
| `push-new` | Publicar un nombre por primera vez |
| `push-version` | Publicar versiones de un paquete propio |
| `unlist` | Ocultar y mostrar versiones |

`vela package push` envía la clave en la cabecera `X-Vela-ApiKey` y solo al origen que elegiste. No sigue redirecciones. Las claves exigen HTTPS, salvo para un servidor en el mismo equipo.

## Publicar una versión inmutable {#publish-an-immutable-version}

El archivo se escribe en un directorio privado mientras se cuenta su tamaño y se comprueba antes de que nada sea visible.

- Debe ser un archivo ZIP dentro de los límites. El tamaño del contenido se mide al leerlo, sin fiarse de lo que declara.
- Se rechazan las rutas que salen del paquete, los enlaces, los nombres repetidos y los que reserva Windows.
- `vela.toml` y `vpkg.json` deben coincidir y cada archivo debe corresponder a su resumen.
- El icono debe ser una imagen PNG real y el archivo readme se sirve como texto.
- Las dependencias deben proceder del mismo registro.

La versión, su lugar en la búsqueda y la nueva lista firmada se hacen visibles en una sola transacción. Cuando dos personas publican la misma versión, una recibe 409. Nadie puede reemplazar ni borrar una versión publicada, ni siquiera su propietario. Solo quien administra el servidor puede [quitarla](#removal).

| Estado | Significado |
| --- | --- |
| 201 | Publicada y firmada |
| 400 | El archivo o su manifiesto no son válidos. `detail` explica el motivo |
| 401 | Falta la clave o la sesión, o es desconocida o ha caducado |
| 403 | El paquete no es tuyo, el prefijo está reservado o la clave no tiene ese permiso. Con `storage_quota_exceeded`, a la cuenta no le queda espacio |
| 408 | La carga tardó demasiado |
| 409 | La versión existe o la quitó la administración. Con `name_too_similar`, el nombre nuevo solo se distingue de otro por los separadores |
| 413 | El archivo es demasiado grande |
| 429 | Demasiadas solicitudes o todos los puestos de carga ocupados. Con `daily_quota_exceeded`, la cuenta ya publicó bastante hoy. `Retry-After` indica cuándo repetir |
| 507 | `registry_full`. El registro no admite más paquetes |

## Cuentas y secretos {#accounts}

- Una contraseña tiene de 10 a 256 caracteres, con al menos cinco distintos. El nombre de usuario, el correo, el nombre del registro y las palabras `vela`, `registry`, `package` y `packages` no cuentan para llegar a ellos. El servidor también rechaza unas 8900 de las [contraseñas más usadas](https://github.com/danielmiessler/SecLists).
- Las contraseñas usan el sistema de resúmenes de ASP.NET Core. Tras diez contraseñas incorrectas en 15 minutos, el nombre escrito queda bloqueado para la red que las envió, y tras cien, para todas. Así, quien es dueño de la cuenta puede entrar desde otro lugar mientras alguien prueba contraseñas. El nombre de usuario y el correo se cuentan por separado, para que las respuestas no revelen que pertenecen a la misma cuenta.
- Diez códigos incorrectos de la verificación en dos pasos bloquean la cuenta para todas las redes, porque quien los envía conoce la contraseña.
- La verificación en dos pasos usa códigos temporales y diez códigos de recuperación de un solo uso. Un código no sirve dos veces. El reloj del teléfono puede tener hasta 30 segundos de error, adelantado o atrasado.
- Una sesión termina 14 días después de su último uso y, como máximo, 30 días después de iniciarse. Está en una cookie `Secure`, `HttpOnly` y `SameSite=Strict`. Una solicitud que use la cookie para cambiar algo debe proceder del propio sitio.
- Iniciar sesión cierra la que ya tenía el navegador. Una cuenta puede tener 50 sesiones, y un inicio de sesión más cierra la más antigua. Cada persona puede [ver sus sesiones y cerrar una](#sessions).
- Las claves de API y las sesiones son aleatorias y la base de datos solo contiene sus resúmenes. No aparecen nunca en el registro de eventos.
- Crear una clave de API exige otra vez la contraseña cuando pasaron más de diez minutos desde el inicio de sesión. Cambiar la contraseña cierra las demás sesiones y borra las claves de API, salvo que la persona decida conservarlas. `reset-password` las borra siempre.
- Cuando una solicitud exige otra vez la contraseña, la sesión recibe además un token nuevo, así que una copia de su cookie deja de servir.
- Activar la verificación en dos pasos exige la contraseña en el mismo caso, y desactivarla exige siempre la contraseña y un código. Las dos acciones cierran las demás sesiones.
- Tras cualquiera de estos cambios, el servidor rechaza los inicios de sesión y las solicitudes que empezaron antes con las credenciales anteriores. La sesión que hizo el cambio sigue con un token nuevo, así que una copia de su cookie deja de servir.
- Una invitación para ser propietario se retira cuando deja de serlo quien la envió. Los propietarios pueden ver y retirar las pendientes.

### Ver y cerrar sesiones {#sessions}

Estas solicitudes usan la cookie de sesión, como las demás de la cuenta.

| Solicitud | Resultado |
| --- | --- |
| `GET /api/v1/account/sessions` | Las sesiones abiertas, con `id`, `createdAt`, `expiresAt` y si es la actual (`current`) |
| `POST /api/v1/account/sessions/ID/end` | Cierra una. El cuerpo es `{"password": "..."}`, o `{}` en los diez minutos posteriores al inicio de sesión |

La lista no dice desde qué dirección o navegador se abrió cada sesión, porque el servidor no lo guarda. Para cerrar todas las demás, cambia la contraseña.

### Lo que queda en tus manos {#account-risks}

Hay cuatro puntos que requieren tu atención.

- Sirve solo el registro y su sitio con el nombre de `Registry__PublicUrl`. Una página de otra aplicación con ese nombre podría usar la sesión de quien la visita.
- Las claves que cifran los secretos de la verificación en dos pasos están en el directorio `protection` de los datos, sin un cifrado propio. Protege el directorio de datos y sus copias como protegerías una base de contraseñas.
- El formulario de alta no puede enviar un correo de confirmación. Cuando una dirección ya está en uso, la respuesta es neutra, pero no es la de una cuenta nueva. Mantén cerradas las altas si eso te preocupa.
- Quien pierde el teléfono y los códigos de recuperación necesita `reset-password` con `--disable-two-factor`. Antes de ejecutarlo, comprueba quién lo pide, con una llamada o en persona y con el mismo cuidado que cuando le diste la cuenta. Un mensaje desde su correo no basta, porque quien se apoderó del buzón puede enviarlo.

## Qué guarda el servidor {#stored-data}

Estos son todos los datos de personas y todos los secretos que guarda el servidor, de más a menos delicados.

| Nivel | Datos | Dónde están y quién puede leerlos |
| --- | --- | --- |
| Secreto | Contraseñas, tokens de sesión, claves de API y códigos de recuperación | En la base de datos solo están sus resúmenes |
| Secreto | Secretos de la verificación en dos pasos | En la base de datos, cifrados con las claves del directorio `protection` |
| Secreto | Las claves de `protection` y la clave de destinos | En archivos que solo necesita leer el servicio. La clave de destinos no está en el directorio de datos ni en las copias |
| Personal | Direcciones de correo | En la base de datos, sin cifrar. La API muestra cada una solo a su propia cuenta |
| Personal | Direcciones desde las que se conectan los clientes | Solo en el [registro de eventos](#security-log). Tú decides quién lo lee y cuánto tiempo lo conservas |
| Interno | Avisos sobre paquetes, prefijos reservados, límites de las cuentas e historial de `audit` | En la base de datos. Quien administra lee los dos primeros con la API y los demás con un comando |
| Interno | Nombre, permisos y fechas de las claves de API, fechas de las sesiones e invitaciones | En la base de datos. La API los muestra a la cuenta, y las invitaciones también a los propietarios del paquete |
| Público | Nombres de las cuentas y sus perfiles, paquetes, propietarios y número de descargas | Cualquiera puede leerlos. Una descarga se cuenta sin la dirección |

Ningún comando borra una cuenta. `disable-account` la cierra y conserva su nombre y su correo, para que nadie más pueda usar ese nombre.

## Claves y algoritmos {#cryptography}

| Clave o valor | Algoritmo | Para qué sirve | Cuánto dura |
| --- | --- | --- | --- |
| Clave raíz, nunca en el servidor | ECDSA P-256 con SHA-256 | Firma el documento que dice qué claves son válidas | El documento dura un año. `renew-trust` firma el siguiente con la misma clave, o la sustituye con `--new-root-key` |
| Clave de destinos | ECDSA P-256 con SHA-256 | Firma la lista de paquetes | Hasta `renew-trust --new-targets-key` |
| Claves de `protection` | AES-256 en modo CBC con HMAC-SHA-256 | Cifran los secretos de la verificación en dos pasos | El servidor crea una nueva cada 90 días, y un inicio de sesión con código vuelve a cifrar el secreto de esa cuenta. Las antiguas leen los secretos de las demás cuentas, así que no las borres |
| Secreto de la verificación en dos pasos, 160 bits aleatorios | HMAC-SHA-1, el predeterminado de RFC 6238 y el único que admiten todas las aplicaciones de códigos | Comprueba los códigos de seis cifras | Hasta que la persona desactive la verificación |
| Contraseña | PBKDF2 con HMAC-SHA-512, 210 000 iteraciones y una sal aleatoria | Comprueba la contraseña | El siguiente inicio de sesión actualiza un resumen con menos iteraciones |
| Token de sesión y clave de API, 256 bits aleatorios | SHA-256 | Encuentra la sesión o la clave | Una sesión, 30 días como máximo, y una clave, un año como máximo |
| Código de recuperación, 140 bits aleatorios | SHA-256 | Sustituye a un código de seis cifras | Un uso |
| Archivo de un paquete | SHA-256 | Detecta un archivo que cambió | Siempre, porque una versión no cambia |
| Certificado y clave para el proxy, solo si [los añades](/es/guides/run-registry#internal-https) | Los de tu certificado, ECDSA P-256 en la guía | Cifran la conexión entre el proxy y el servidor | La fecha del certificado, 365 días en la guía |

Cada clave sirve solo para lo que dice su fila. Los tres resúmenes de valores aleatorios no llevan sal, porque nadie puede probar tantos valores. El certificado y la clave de la dirección pública son de tu proxy, y el servidor no los tiene.

La excepción son los códigos de recuperación de 10 caracteres. Las versiones anteriores los creaban con 50 bits aleatorios, y quien tenga una copia de la base de datos podría averiguarlos. Todavía sirven. Para sustituirlos, desactiva la verificación en dos pasos y actívala otra vez.

## Cabeceras de las respuestas {#headers}

Todas las respuestas a una solicitud HTTP válida llevan estas cabeceras, para que un navegador que abra una directamente no cargue, ejecute ni incruste nada.

| Cabecera | Valor |
| --- | --- |
| `Content-Security-Policy` | `default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'` |
| `X-Content-Type-Options` | `nosniff` |
| `Referrer-Policy` | `no-referrer` |
| `Strict-Transport-Security` | `max-age=31536000`, solo con HTTPS |

La última indica a los navegadores que usen solo HTTPS con esta dirección durante un año. El proxy debe indicar el protocolo en `X-Forwarded-Proto`, como explica [la guía](/es/guides/run-registry#server). Las páginas del sitio web de la galería no forman parte de este servidor y necesitan sus propias cabeceras.

## Registro de seguridad {#security-log}

El servidor escribe una entrada en su registro de eventos por cada uno de estos sucesos. Antes de la línea del suceso hay otra con la hora en UTC, el nivel y la categoría `Vela.Registry.Server.SecurityLog`.

```text
signed-in account=ana key=- client=203.0.113.7 subject=-
version-published account=ana key=4f1c09d2a7b35e68 client=203.0.113.7 subject=acme.http 1.2.0
refused code=invalid_credentials account=ana key=- client=198.51.100.9 request=POST /api/v1/auth/login detail=The account or the password is not correct.
```

| Suceso | Cuándo se anota |
| --- | --- |
| `account-registered`, `signed-in`, `signed-out`, `session-ended` | Se crea una cuenta, o se abre o se cierra una sesión. Iniciar sesión cierra también la que tenía el navegador |
| `password-changed`, `two-factor-enabled`, `two-factor-disabled` | Cambian las credenciales |
| `profile-changed` | Cambia el nombre público, el texto o el sitio web de una cuenta |
| `api-key-created`, `api-key-deleted` | Cambia una clave de API. El `subject` es su `id`, el que ve la cuenta |
| `version-published`, `version-listed`, `version-unlisted`, `version-deprecated`, `deprecation-removed` | Cambia una versión |
| `owner-invited`, `owner-removed`, `invitation-accepted`, `invitation-declined` | Cambian los propietarios de un paquete. Retirar una invitación también es `owner-removed` |
| `package-reported` | Alguien avisa de un paquete. El texto solo está en la base de datos |
| `prefix-reserved`, `prefix-released` | Quien administra cambia un prefijo reservado |
| `refused` | El servidor rechaza un cambio. `code` es el de la respuesta |

Una línea `refused` tiene el nivel `Warning` cuando la contraseña o el código son incorrectos, la clave de API no es válida, falta la sesión o el permiso, o se supera un límite. Las demás, como los datos que no son válidos, tienen el nivel `Information`. Su `detail` es `-` cuando algo no existe o un paquete no es válido, porque lo que alguien escribió puede ser una dirección de correo. Un contenido que el servidor no puede leer también lleva `account=-`, porque el servidor busca la sesión después. Una dirección, un método o un tipo de contenido que el servidor no tiene no cambian nada y no se anotan.

`key` es el `id` de la clave de API que hizo la solicitud y `client` es la dirección que ve el servidor, así que configura `TrustedProxies` si tienes un proxy. Las contraseñas, los códigos, los tokens, las claves y los correos no aparecen nunca. Un inicio de sesión rechazado de una cuenta que no existe lleva `account=-`, porque hay quien escribe la contraseña en el campo del nombre.

Las lecturas rechazadas no se anotan, porque se pueden repetir muchas veces. Búscalas en el registro de tu proxy. De las solicitudes que superan los límites generales se anotan diez por minuto como máximo, y la siguiente línea dice cuántas faltan. Lo demás todavía puede crecer si llega desde muchas direcciones, así que limita el tamaño del registro, como hace [el ejemplo](/es/guides/run-registry#server). Con ese límite, muchas solicitudes rechazadas expulsan los sucesos más antiguos. Si quieres conservarlos como prueba, envía el registro a otro sistema.

`reset-password`, `create-admin` y los comandos que quitan paquetes o cambian límites se ejecutan fuera del servidor. Están en el historial que muestra `audit`.

## Quitar un paquete malicioso {#removal}

Ocultar una versión evita que la elijan los proyectos nuevos, pero los que la tienen bloqueada aún pueden descargarla. Quien administra el servidor la quita con estos comandos, también mientras está en marcha.

| Comando | Quita |
| --- | --- |
| `remove-version NAME VERSION` | Una versión |
| `remove-package NAME` | Todas las versiones, y bloquea el nombre |
| `disable-account HANDLE` | Todas las versiones que publicó la cuenta, sus sesiones, sus claves de API y sus avisos. La cuenta no puede iniciar sesión |

Sin `--yes` solo dicen lo que quitarían. `--reason TEXT` se guarda en el historial que muestra `audit`. Los archivos y las entradas de la lista firmada desaparecen a la vez, y un número de versión quitado no se vuelve a aceptar. La excepción es `import` con exactamente el mismo archivo, que recupera la versión y sirve para corregir un error. Un nombre quitado también bloquea los nuevos que solo cambian los separadores. Si una cuenta debe tener uno de ellos, resérvale un prefijo.

El servidor no puede resolver tres cosas.

- Un proyecto que restauró la versión conserva su copia en la caché.
- Las copias de seguridad anteriores todavía contienen la versión. Ejecuta el comando otra vez después de restaurar una.
- `disable-account` deja los paquetes en los que también publicaron otras personas. Si nadie más es propietario de uno, `import --owner` le asigna uno.

## Metadatos firmados {#signed-metadata}

La fuente sirve estos archivos en `/v3/tuf`.

- `root.json`, la raíz actual, y `1.root.json`, `2.root.json` y los siguientes, con los que un cliente comprueba una rotación paso a paso.
- `targets.json`, la lista firmada de todos los archivos con su tamaño y su resumen, además de las versiones ocultas.

El servidor vuelve a firmar `targets.json` al arrancar, a la mitad de su validez y con cada publicación, siempre con una versión mayor. Los clientes rechazan una lista caducada o más antigua que la que ya vieron, por lo que una copia que alguien siga sirviendo deja de funcionar.

`vela.lock` anota el SHA-256 de cada archivo. Una restauración rechaza otro archivo para una versión bloqueada aunque la firma sea válida, así que un servidor comprometido no puede cambiar lo que usa un proyecto existente. Un proyecto que aún no bloqueó la versión solo cuenta con la firma.

La raíz caduca un año después de `init-trust` o `renew-trust`. Si se pasa esa fecha, las restauraciones fallan para todos hasta que la renueves.

## Verificación {#verification}

`tests/Vela.Registry.Server.Tests` inicia el servidor real en este equipo. Comprueba cuentas, claves, propiedad, límites, publicaciones simultáneas, caducidad, rotación de claves y copias restauradas. También recorre el proceso completo con el comando real, que incluye publicar, confiar, agregar, restaurar y ejecutar.
