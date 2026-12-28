---
title: "Modelo de seguridad"
description: "Controles de los paquetes, adaptadores y cadena de suministro."
---

# Modelo de seguridad

El informe del repositorio `security_best_practices_report.md` documenta las correcciones SEC-01 a SEC-12. Esta página resume las opciones predeterminadas de las herramientas.

## Registros y paquetes {#registries-and-packages}

- **Publicación autenticada e inmutable.** El [registro propio](/es/registry-security) solo acepta un paquete de sus propietarios, con una clave de API limitada por permisos, patrón de nombres y caducidad, o desde una sesión iniciada. Una versión existente produce 409. Las cargas se limitan a 32 MiB durante la transmisión. El archivo debe poder extraerse con seguridad y coincidir con su propia lista de resúmenes.
- **Restauraciones firmadas.** En HTTP(S), los destinos firmados TUF determinan la versión y los límites de descarga. La raíz procede de `vela package trust --fingerprint`, `--trusted-root`, `VELA_TUF_ROOT` o una fijación anterior por origen. La confianza en el primer uso requiere `VELA_TRUST_ON_FIRST_USE=1` y, para HTTP sin cifrar fuera del equipo, también `VELA_ALLOW_INSECURE_TOFU=1`. Los registros sin firma requieren `--allow-unsigned` o `VELA_ALLOW_UNSIGNED=1`. La caché registra el origen y la compilación comprueba su correspondencia.
- **Credenciales.** Windows cifra las claves de la galería con DPAPI para el usuario actual y migra los valores antiguos al escribirlos. En Unix solo el propietario debe tener acceso. La publicación fuera de la interfaz local exige HTTPS y el índice del servicio no puede llevar el destino a HTTP ni a otro origen. Ningún registro incorporado puede recibir una clave por error.

## Herramientas del compilador {#tools}

- **Programas.** `vela` inicia `dotnet`, Clang y el enlazador de un kernel con su ruta completa. Los busca en las carpetas absolutas de `PATH`, el enlazador también junto a Clang y, en Windows, Clang también donde lo instalan LLVM y Visual Studio. El adaptador de depuración busca `vela` en su propia carpeta y después en `PATH`. `VELA_CLANG`, `VELA_LLD`, `VELA_PATH` y `velaPath` aceptan una ruta o un nombre que buscar.
- **Runtime.** Una compilación usa los proyectos del runtime que están instalados con el compilador. La carpeta de tu programa no cambia cuáles son.
- **Enlaces.** `vela doc` y `vela portable` no escriben a través de un enlace simbólico que esté dentro de la carpeta de trabajo, porque un proyecto puede incluir uno. Se detienen y dicen cuál es. Siguen los enlaces de otras carpetas.
- **Mensajes.** Los caracteres de control y las marcas de dirección de un archivo fuente, un manifiesto o la respuesta de un registro son caracteres visibles en los mensajes de `vela`, como `␛`. La salida de tu programa no cambia.

## Adaptadores de ejecución {#runtime-adapters}

- **SQL.** Usa `execute_params` y `query_params` para vincular los valores en el controlador.
- **Cliente HTTP.** Solo las cabeceras que no pueden ser secretas siguen una redirección a otro origen o de HTTPS a HTTP. `http.add_header` rechaza los saltos de línea. El búfer se limita a 32 MiB. Cada lectura por bloques tiene su propio tiempo máximo.
- **Servidor HTTP.** Los [filtros](/es/guides/rest#filters) se ejecutan antes de cualquier respuesta, salvo las comprobaciones de salud. Los fallos de una ruta producen `internal_error` y el motivo va al registro. Si el cuerpo excede el límite se devuelve 413. TLS empieza en la versión 1.2, también en gRPC. Todas las respuestas llevan `X-Content-Type-Options: nosniff` y ninguna dice qué servidor las envía.
- **Procesos.** `system.exec` inicia el programa que `system.which` encuentra en `PATH`, nunca uno de la carpeta actual, y no usa un intérprete de órdenes. Windows ejecuta los archivos `.cmd` y `.bat` con `cmd.exe`, por lo que sus argumentos no pueden contener comillas dobles, signos de porcentaje ni saltos de línea. El límite de tiempo incluye la salida, aunque un proceso en segundo plano la mantenga abierta.
- **Colecciones.** El hash de una clave depende de un secreto de cada proceso, así que un cliente no puede elegir claves que vuelvan lento un mapa o un conjunto. Esto incluye números, fechas, textos, tuplas, records, structs, enums y valores opcionales, también detrás de una interfaz o de `Any`. `FrozenMap` y `FrozenSet` no lo prometen: úsalos solo con claves de confianza. Todos los valores de `Secret`, y todos los `CryptoKey` de un mismo tamaño, tienen el mismo hash, que no dice nada de ellos, así que no uses muchos como claves.
- **Depuración.** Las tramas DAP se limitan a 16 MiB. El canal local requiere un token de sesión y limita la duración de la negociación. El adaptador cierra el puerto cuando se conecta el programa.

## Funciones para tu programa {#functions}

- **Contraseñas.** `crypto.hash_password` usa PBKDF2 con HMAC-SHA-256 y 600 000 iteraciones. El texto guardado nombra el algoritmo y su coste. Argon2id no está incluido.
- **Cifrado.** `crypto.encrypt` usa AES-256-GCM y elige el nonce. El contexto une un valor a su lugar. Un programa no puede seleccionar un modo ni un nonce, y el [formato](/es/guides/secrets-and-encryption#format) no cambiará.
- **Secretos.** Un `Secret` y un `CryptoKey` escriben `***` en la salida, en los logs y en JSON. El mensaje de un fallo nunca contiene una contraseña, una clave ni un secreto. La memoria del programa no se borra.
- **Firmas.** `crypto.verify_hmac_sha256` compara en tiempo constante.
- **Archivos.** `io.child` rechaza un nombre que sale de su carpeta, y los archivos temporales son privados del usuario actual en Linux y macOS.

Consulta los límites de cada una en [Secretos y cifrado](/es/guides/secrets-and-encryption).

## Cadena de suministro {#supply-chain}
La restauración y compilación convierten las advertencias NU190x en errores con `NuGetAuditMode=all`. La integración continua ejecuta pruebas en varias plataformas, CodeQL para C#, JavaScript y los flujos, fuzzing del código que lee archivos y mensajes ajenos, una búsqueda de secretos y una revisión de paquetes vulnerables y obsoletos. Dependabot actualiza NuGet, npm y GitHub Actions. Puedes [comprobar dónde se creó una descarga y qué contiene](/es/release/installers#verify). `global.json` fija el SDK y permite `latestFeature` dentro de la versión seleccionada.

Un paquete con una vulnerabilidad conocida se actualiza o se quita antes que nada, sea cual sea su gravedad. Hasta entonces fallan las comprobaciones de todos los cambios. Un paquete que sus autores abandonaron solo puede seguir con una excepción revisada, que tiene un último día. Las demás actualizaciones se revisan cada semana.

Una compilación no ejecuta los archivos de MSBuild, los analizadores ni los generadores de código de los paquetes de la sección `[nuget]` de tu programa, ni los de sus dependencias. El código de un paquete se ejecuta cuando tu programa lo llama. Aun así, compila solo programas en los que confíes.

En una compilación, NuGet lee la configuración de tu usuario y la del equipo, y los archivos `NuGet.Config` desde tu carpeta de usuario hasta la raíz de la unidad. No lee ningún otro, como uno que esté junto al compilador o a tu programa. Para usar un origen privado, añádelo al [`NuGet.Config` de tu usuario](https://learn.microsoft.com/nuget/consume-packages/configuring-nuget-behavior). Una compilación no instala, actualiza ni repara los workloads del SDK. Para eso, usa `dotnet workload`.
