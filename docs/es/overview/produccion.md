---
title: Preparación para producción
description: Límites y evidencia de pruebas de la CLI, los módulos, la API de tareas y la publicación de Vela.
lang: es-MX
---

# Preparación para producción

**No hay una certificación de que Vela sea 100 % apto para producción en todos los entornos.** Lo que sí se puede comprobar es que un conjunto concreto de operaciones funciona en una plataforma y con unas entradas determinadas. Usa las siguientes comprobaciones para decidir si ese conjunto cubre tu aplicación.

## Para qué sirve la 0.9 {#where-0-9-fits}

| Programa | Qué aconsejamos |
| --- | --- |
| Programas de consola, herramientas internas y procesos de datos | Úsala, con pruebas propias. |
| Servicios HTTP pequeños y medianos | Úsala después de una prueba con tu propia carga, y lee [los límites abiertos](#open-limits). |
| Pagos, datos médicos y sistemas que no pueden detenerse | Espera a la 1.0. Nadie ajeno al proyecto ha revisado todavía la seguridad de Vela. |

El lenguaje aún puede cambiar antes de la 1.0. El [historial de cambios](../release/changelog) nombra cada cambio que rompe un programa.

## Evidencia de esta revisión

Entorno local de referencia en Windows x64, con la configuración Release y los ejemplos del [árbol de desarrollo](https://github.com/stescobedo92/VelaMiniCompiler/tree/master/examples/packages).

| Componente | Comprobación realizada | Límite del resultado |
| --- | --- | --- |
| Suite de la solución, 23 de diciembre de 2026 | 3 137 pruebas aprobadas, 0 fallidas y 1 omitida en 15 proyectos de pruebas, con el SDK de .NET 10.0.405 | La prueba omitida depende del servicio externo `httpbin.org`. |
| Ejemplos | Diez pruebas de integración y cinco del workspace. PostgreSQL se prueba aparte. | [Reproducir los ejemplos](./development) con el compilador de la misma revisión. |
| Compilador y CLI | Compilación de la solución, comprobación de firma del catálogo, localización de SDK y ocho adaptadores | Detectar un adaptador no comprueba una conexión ni la distribución en cada sistema operativo. |
| Paquetes | Dos miembros del workspace, importaciones entre archivos, visibilidad, ciclos, ubicaciones de errores y reutilización de sintaxis | No implica paridad entre compilación y navegación del editor. |
| Inventario | Dos pruebas, incluida la reserva del último artículo y el rechazo de cantidades inválidas. Publicación Native AOT en Windows x64 y ejecución con salida `7`. | Un ejecutable de consola de este ejemplo. |
| API de tareas | Tres pruebas con JSON, transacciones SQLite, servidor HTTP, lectura de OpenAPI y ciclo CRUD. Ejecución del binario publicado y comprobación de la respuesta real con sangría en Swagger UI desde el navegador | Loopback y datos de prueba. Sin prueba de carga sostenida, alta disponibilidad ni acceso público. |
| Publicación HTTP + SQLite | En Windows x64 la carpeta predeterminada con framework ocupó 3,62 MiB. [Native AOT explícito](./development#aot) generó 18,72 MiB. Ambos sirvieron Swagger y la ruta de listado. | Ambos superan el objetivo de 3 MiB. La prueba nativa comprueba alta y consulta con una base temporal. Distribuye las migraciones por separado. |
| SQLite y Native AOT | [Ejecutable de Windows x64](./development#aot) con registros anidados y migraciones reversibles | El paquete de 5,21 MiB supera el objetivo de 3 MiB. |
| Editor | Definiciones, referencias y renombrado entre archivos con cambios sin guardar | Los símbolos homónimos de otros módulos conservan su nombre en la prueba. |
| Autorización | Controlador compilado en Vela con JWT. Sin token devolvió 401, con rol de lectura 403 y con rol de administración 200. | Emisor y claves temporales en la máquina de prueba. |
| PostgreSQL | [Prueba de integración en PostgreSQL 17.12](./support#transactions) con tablas temporales, parámetros tipados, varias filas, reversión, confirmación y migraciones inversas | Una conexión local. Quedan por comprobar el pool, la conmutación por error y las cargas concurrentes. |
| Optimizador de la 0.9 | 351 programas al azar dieron los mismos 9 531 resultados y 179 134 fallos con el optimizador y sin él. Para la 0.9.1, 253 programas con bucles al azar sobre arreglos dieron los mismos 52 421 resultados y 37 822 fallos. Para la 0.10.0, 5 349 [bucles paralelos](../guides/parallel) al azar que el compilador acepta dieron los mismos resultados hacia delante, hacia atrás y en varios núcleos. Para la 0.12.0, 342 simulaciones al azar con objetos en listas dieron los mismos 60 501 resultados y 15 959 fallos, y 687 programas con sumas al azar dieron los mismos resultados. Para la 0.13.0, 158 programas con productos, sumas, filas y repeticiones al azar dieron los mismos 14 661 resultados y 21 661 fallos. Para la 0.14.0, 556 programas con listas de listas, tablas y sumas de enteros al azar dieron los mismos 167 912 resultados y 37 581 fallos | Los programas al azar usan números, arreglos, funciones y bucles. No usan la red ni bases de datos. |
| Servidor HTTP con carga | 4,6 millones de peticiones en un minuto en Linux, mientras cambiaban las claves y se iban clientes. La memoria creció 4,6 MB. | Cliente y servidor en el mismo equipo. |
| Programas de la 0.8.1 | Una API REST con 32 pruebas y una biblioteca con 51 pasan con la 0.9 | La API necesitó [un cambio en su filtro](../release/changelog#v0-9-0). |
| [Rendimiento](./performance) | Diecinueve programas y un servidor HTTP, comparados con C++, Rust, Go y C# | Un solo equipo con Windows. |
| [Vela 0.8.0](../release/changelog#v0-8-0) | [Una aplicación para la web, Android y el escritorio](../guides/apps), [GraphQL](../guides/graphql) y [gRPC](../guides/grpc) con tipos, [políticas de acceso](../guides/protect-api) y un [registro de paquetes firmado](../guides/publish-packages) | Quedan sin comprobar el escritorio de macOS con una ventana real, un teléfono físico e iOS. |
| [Vela 0.7.0](./next) | [Aplicaciones y firmware](./platforms), comprobación de ABI, YAML tipado y detección de cambios de esquema | La ejecución en ARM64 de Android y la temporización de hardware siguen pendientes. |
| [Vela 0.6.0](./release-06) | YAML nativo, SQL verificado, C17, C++17, Chrome, Node y WASI Preview 1 | Seis tipos escalares y entradas de registros planos en la ruta portable. |

### Cómo interpretar el 100 %

`vela test . --coverage` cuenta **sentencias ejecutadas**. En la API de esta revisión se obtuvieron los siguientes valores.

| Archivo | Sentencias ejecutadas | Cobertura |
| --- | ---: | ---: |
| `src/data/repository.vela` | 19 de 19 | 100 % |
| `src/web/routes.vela` | 62 de 62 | 100 % |
| `src/main.vela` | 7 de 14 | 50 % |
| `tests/tasks.vela` | 67 de 67 | 100 % |
| **Total del informe** | **155 de 162** | **95,7 %** |
| Código de la aplicación, excluyendo el archivo de pruebas | 88 de 95 | 92,6 % |

El ejecutor de pruebas sustituye `main` para controlar el puerto y la conexión. Las siete sentencias de arranque se comprobaron aparte mediante el ejecutable. El informe no mide todas las ramas posibles, combinaciones de entradas, condiciones de carrera ni recuperación tras una caída.

## Repetir las verificaciones

Desde la raíz, con la [CLI de desarrollo](./modulos#preparar-la-cli), ejecuta lo siguiente.

~~~powershell
dotnet build Vela.slnx -c Release
dotnet test Vela.slnx -c Release --no-build
dotnet $vela doctor
dotnet $vela workspace check examples/packages
dotnet $vela workspace test examples/packages
Push-Location examples/packages/tasks-api
try {
    dotnet $vela test . --coverage
    dotnet $vela build . --mode framework-dependent
} finally {
    Pop-Location
}
~~~

El proyecto genera `coverage/coverage.json`. Para verificar los paquetes de instalación, consulta las [pruebas de instaladores](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/package-smoke.yml). Comprueba también el [flujo CI](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) de la revisión que estés evaluando. Los resultados de una ejecución local y los de la matriz remota pueden diferir. Conserva el identificador de commit, la plataforma, las versiones de SDK, el informe y el artefacto que hayas probado.

## Elegir cómo publicar

| Modo | Qué distribuir | Cuándo usarlo |
| --- | --- | --- |
| `native-aot` | Artefacto nativo y las bibliotecas externas que necesite | CLI y bibliotecas compatibles. Usa un host de compilación admitido y comprueba la cadena de herramientas nativas. |
| `framework-dependent` | Carpeta publicada y runtime compatible en el destino | API del ejemplo, GUI y otros proyectos con adaptadores |
| `single-file` | Ejecutable autocontenido y archivos externos de la aplicación | Si necesitas agrupar el runtime en un archivo. Conserva aparte migraciones, configuración y datos. |

En Vela 0.6.0 algunos adaptadores usan el runtime compartido aunque solicites AOT. Desde Vela 0.7.0, `--mode native-aot` debe producir un binario nativo o fallar. Para desplegarlo, prueba el binario en el sistema de destino, incluye todas las dependencias nativas y valida la interfaz con una ventana real. Consulta [las pruebas por adaptador](./next#adapters) y las [limitaciones de Native AOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/).

## Antes de exponer una API

| Área | Criterio de aceptación propuesto |
| --- | --- |
| Acceso | Define quién puede leer y cambiar cada recurso. Prueba usuarios sin sesión y usuarios sin permisos. Documentar Bearer en Swagger solo publica metadatos. |
| Transporte | Configura TLS y [el proxy](../guides/protect-api#proxy) según tu entorno. [Limita las peticiones de cada cliente](../guides/protect-api#limits) y activa [las cabeceras que protegen a los navegadores](../guides/protect-api#browser-headers). Decide quién puede abrir Swagger. |
| Datos | Usa parámetros SQL. [Cifra la conexión con PostgreSQL](../guides/data#postgres-tls). Prueba migraciones desde la versión anterior, reversión de transacciones y recuperación desde una copia verificada. Asigna una conexión por unidad de trabajo o sincroniza el acceso compartido. |
| Operación | Mide latencia, errores, saturación y consumo de memoria con la carga prevista. Separa la comprobación de vida de la disponibilidad de la base de datos. Evita registrar credenciales y cuerpos sensibles. |
| Distribución | Prueba el artefacto en un equipo limpio. Conserva la versión anterior, la configuración y un procedimiento de reversión probado. |

Las guías de [seguridad de ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/security/?view=aspnetcore-10.0), [copias de SQLite](https://www.sqlite.org/backup.html) y [seguridad de Vela](/es/reference/security) permiten profundizar en esos controles.

## Límites abiertos {#open-limits}

Una revisión de la biblioteca base para la 0.9 encontró 27 debilidades, y 19 están cerradas. Estas son las demás, con lo que puedes hacer mientras tanto.

| Límite | Qué hacer |
| --- | --- |
| Una conexión con PostgreSQL solo se cifra si el servidor lo ofrece, y no comprueba el certificado | Escribe [`SSL Mode=VerifyFull`](../guides/data#postgres-tls) en la cadena de conexión. |
| `issue_token` solo firma con HS256, así que quien puede comprobar uno de sus tokens también puede crearlo | No compartas la clave con otro servicio. Para aceptar los tokens de otro programa, usa [sus claves públicas](../guides/protect-api#public-keys). |
| `use_tls` lee el certificado una sola vez | Reinicia el servidor después de renovarlo, o deja TLS en manos de un proxy. |
| Un cliente gRPC no pregunta si un certificado fue revocado | Usa certificados de corta duración. |
| `request_get` y `client_post` devuelven el cuerpo de un error como si fuera una respuesta | Usa las funciones que devuelven un `HttpResponse` y comprueba `status`. |
| `vela.core.random` y los identificadores de `vela.core.uuid` no son secretos | Crea los tokens con `crypto.random_token`. |
| La introspección de GraphQL está activada mientras no la apagues | Llama a [`gql.introspection(schema, false)`](../guides/graphql) si el esquema es privado. |
| Una función de WebSocket no recibe al usuario, y no hay límite de conexiones | Limita las conexiones en el proxy. |

## Qué sigue pendiente {#que-sigue-pendiente}

De estos puntos aún no hay evidencia:

- **Semanas de funcionamiento continuo.** Las pruebas de carga duraron segundos o minutos.
- **Una revisión de seguridad externa.**
- **El rendimiento HTTP en Linux y macOS.** La comparación se hizo en Windows.
- **Los instaladores no están firmados**, así que Windows y macOS avisan de que no conocen al autor.

En tu proyecto, mide el mismo programa en el mismo entorno y con los mismos datos. Anota el arranque, el tamaño distribuido, la memoria y la latencia bajo carga. Consulta la [evolución del compilador](./evolucion).
