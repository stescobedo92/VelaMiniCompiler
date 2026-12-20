---
title: "Seguridad del registro propio"
description: "Configura el servidor de archivos .vlpkg, los límites de publicación y las raíces de confianza."
---

# Seguridad del registro propio

`Vela.Registry.Server` distribuye dependencias `.vlpkg`. La galería `.vpkg` de `vela package push` usa otro protocolo. Las lecturas son públicas y las publicaciones requieren una credencial configurada.

## Configurar la publicación {#configure-publication}
Configura `RegistryRoot` en un directorio donde solo puedan escribir el servicio y su administrador. Proporciona `Registry:ApiKey` mediante un proveedor de secretos o `Registry__ApiKey` en el entorno. Utiliza una clave aleatoria de 32 a 512 caracteres sin espacios. Mantenla fuera del repositorio.

Sin clave, el servidor funciona en modo de solo lectura. La única credencial permite publicar cualquier paquete, sin separación de propietarios. Para rotarla actualiza el secreto y reinicia el servicio.

La publicación exige HTTPS de forma predeterminada. Configura un punto de conexión Kestrel y su certificado con ASP.NET Core. Reserva `Registry__AllowInsecureHttp=true` para desarrollo local aislado. Evita que cabeceras reenviadas desde orígenes sin confianza decidan si se ha autenticado el transporte.

Presenta una única credencial mediante una de estas cabeceras.

- `Authorization: Bearer <clave>`
- `X-Api-Key: <clave>`
- `X-Vela-ApiKey: <clave>`

La ausencia de credenciales o los valores incorrectos, duplicados o ambiguos producen 401. El servidor compara los resúmenes SHA-256 en tiempo constante y excluye las claves de sus errores.

## Publicar una versión inmutable {#publish-an-immutable-version}
Envía los bytes del paquete como cuerpo de la siguiente solicitud.

```http
POST /packages/acme.demo/1.0.0
Authorization: Bearer <publisher-key>
Content-Type: application/zip
```

El identificador empieza por una letra ASCII minúscula. Admite minúsculas, dígitos, puntos, guiones bajos y guiones, con un máximo de 128 caracteres. Se rechazan puntos consecutivos o finales y nombres de dispositivos de Windows. La versión debe tener la forma canónica `major.minor.patch`. El nombre y la versión de `vela.toml` deben coincidir exactamente con la URL.

El servidor prepara la carga, limita la extracción, valida el manifiesto y publica el archivo y sus metadatos mediante un cambio de nombre de directorio. Las solicitudes ven versiones completas. Reemplazar una versión, incluso en publicaciones simultáneas, devuelve 409. Publica una nueva versión y controla los permisos del directorio en el sistema operativo.

| Estado | Significado |
| --- | --- |
| 201 | Archivo y manifiesto publicados |
| 400 | Ruta, archivo, manifiesto, expansión o cuerpo inválidos. Un cliente desconectado puede quedarse sin respuesta. |
| 401 | Credenciales ausentes o inválidas o transporte inseguro |
| 409 | Versión existente |
| 413 | Carga comprimida demasiado grande |
| 429 | Todos los puestos de validación ocupados |

La sección `Registry` controla los límites. En variables de entorno sustituye `:` por `__`.

| Opción | Predeterminado | Intervalo |
| --- | --- | --- |
| `Registry:MaxPackageBytes` | 32 MiB | 1 byte a 256 MiB |
| `Registry:MaxExpandedBytes` | 256 MiB | 1 byte a 256 MiB |
| `Registry:MaxArchiveEntries` | 10 000 | 1 a 10 000 |
| `Registry:MaxConcurrentUploads` | 4 | 1 a 64 |

La validación rechaza escapes de ruta, duplicados, enlaces simbólicos y archivos especiales. La expansión se mide durante la lectura. También se rechazan lecturas y escrituras a través de enlaces bajo la raíz de almacenamiento. Los límites se aplican por carga. Supervisa el espacio de disco disponible.

## Metadatos firmados {#signed-metadata}
El administrador publica bajo `RegistryRoot/tuf` los archivos `root.json` con la raíz actual, `1.root.json`, `2.root.json` y versiones consecutivas para verificar rotaciones, y `targets.json` con tamaños y resúmenes firmados.

Las rutas públicas son `/tuf/root.json`, `/tuf/{version}.root.json` y `/tuf/targets.json`. Las versiones deben ser enteros positivos canónicos. El punto de carga de paquetes no escribe estos archivos.

La publicación del paquete no firma los metadatos ni distribuye claves. Actualiza los destinos mediante el proceso de firma administrativo antes de restaurar con una raíz de confianza. Distribuye la raíz inicial mediante un canal autenticado independiente.

## Verificación {#verification}
`tests/Vela.Registry.Server.Tests` usa Kestrel local para comprobar autenticación, transporte, lectura pública, rutas, identidad de archivos, límites de carga y expansión, cuerpos truncados, concurrencia inmutable y raíces versionadas. No requiere un registro desplegado.
