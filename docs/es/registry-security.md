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
| `Registry__ReadRequestsPerMinute` | 1200 | Lecturas por dirección o usuario |
| `Registry__WriteRequestsPerMinute` | 60 | Escrituras por dirección o usuario |
| `Registry__AuthRequestsPerMinute` | 10 | Inicios de sesión, altas y solicitudes parecidas |
| `Registry__TargetsLifetimeDays` | 14 | Validez de una firma. El servidor la renueva a la mitad de este plazo |

Incluye solo tu propio proxy en `TrustedProxies`. Cualquiera dentro de ese intervalo puede elegir la dirección que cuentan los límites.

## Configurar la publicación {#configure-publication}

Cualquier cuenta puede publicar un nombre que nadie use y pasa a ser su propietaria. Solo quienes son propietarios pueden publicar más versiones, ocultarlas, marcarlas como obsoletas o invitar a otras personas. La administración puede reservar un prefijo, como `acme`, para una cuenta. Desde entonces solo esa cuenta puede crear nombres que empiecen por `acme.`, que aparecen como verificados.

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

La versión, su lugar en la búsqueda y la nueva lista firmada se hacen visibles en una sola transacción. Cuando dos personas publican la misma versión, una recibe 409. Nadie puede reemplazar ni borrar una versión publicada, ni siquiera su propietario.

| Estado | Significado |
| --- | --- |
| 201 | Publicada y firmada |
| 400 | El archivo o su manifiesto no son válidos. `detail` explica el motivo |
| 401 | Falta la clave o la sesión, o es desconocida o ha caducado |
| 403 | El paquete no es tuyo, el prefijo está reservado o la clave no tiene ese permiso |
| 409 | La versión existe |
| 413 | El archivo es demasiado grande |
| 429 | Demasiadas solicitudes o todos los puestos de carga ocupados |

## Cuentas y secretos {#accounts}

- Las contraseñas usan el sistema de resúmenes de ASP.NET Core. Tras diez contraseñas o códigos incorrectos en 15 minutos, la cuenta no admite inicios de sesión durante el resto de ese plazo.
- La verificación en dos pasos usa códigos temporales y diez códigos de recuperación de un solo uso. Un código no sirve dos veces.
- Las sesiones duran 14 días en una cookie `Secure`, `HttpOnly` y `SameSite=Strict`. Una solicitud que use la cookie para cambiar algo debe proceder del propio sitio.
- Las claves de API y las sesiones son aleatorias y la base de datos solo contiene sus resúmenes. No aparecen nunca en el registro de eventos.

Hay tres puntos que requieren tu atención.

- Las claves que cifran los secretos de la verificación en dos pasos están en el directorio `protection` de los datos, sin un cifrado propio. Protege el directorio de datos y sus copias como protegerías una base de contraseñas.
- El formulario de alta no puede enviar un correo de confirmación. Cuando una dirección ya está en uso, la respuesta es neutra, pero no es la de una cuenta nueva. Mantén cerradas las altas si eso te preocupa.
- Ningún comando borra un paquete malicioso. La administración puede ocultarlo para que los proyectos nuevos no lo elijan, pero quienes lo tengan bloqueado aún pueden descargarlo.

## Metadatos firmados {#signed-metadata}

La fuente sirve estos archivos en `/v3/tuf`.

- `root.json`, la raíz actual, y `1.root.json`, `2.root.json` y los siguientes, con los que un cliente comprueba una rotación paso a paso.
- `targets.json`, la lista firmada de todos los archivos con su tamaño y su resumen, además de las versiones ocultas.

El servidor vuelve a firmar `targets.json` al arrancar, a la mitad de su validez y con cada publicación, siempre con una versión mayor. Los clientes rechazan una lista caducada o más antigua que la que ya vieron, por lo que una copia que alguien siga sirviendo deja de funcionar.

La raíz caduca un año después de `init-trust` o `renew-trust`. Si se pasa esa fecha, las restauraciones fallan para todos hasta que la renueves.

## Verificación {#verification}

`tests/Vela.Registry.Server.Tests` inicia el servidor real en este equipo. Comprueba cuentas, claves, propiedad, límites, publicaciones simultáneas, caducidad, rotación de claves y copias restauradas. También recorre el proceso completo con el comando real, que incluye publicar, confiar, agregar, restaurar y ejecutar.
