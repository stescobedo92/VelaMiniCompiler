---
title: "Ejecutar un registro propio"
description: "Crea las claves de firma, inicia el servidor o exporta una fuente estática y mantenlos con copias y firmas vigentes."
---

# Ejecutar un registro propio

Hay dos maneras de alojar paquetes.

- **El servidor** (`vela-registry`) ofrece cuentas, claves de API, búsqueda, descargas y publicación. Es un proceso con un directorio de datos.
- **Una fuente estática** es una carpeta de archivos para cualquier alojamiento web, como GitHub Pages. Es de solo lectura y los paquetes se agregan exportándola otra vez.

Los clientes usan ambas igual y comprueban las mismas firmas. La página de [seguridad del registro](/es/registry-security) explica qué garantiza el servidor y qué queda en tus manos.

## 1. Crear las claves {#keys}

Hazlo en tu equipo, no en el servidor.

```sh
dotnet run --project src/Vela.Registry.Server -- init-trust --out trust
```

| Directorio | Contenido | Dónde debe estar |
| --- | --- | --- |
| `trust/offline` | La clave raíz | En tu equipo o en una unidad cifrada, con una copia. Nunca en el servidor |
| `trust/keys` | La clave de destinos y `1.root.json` | En el servidor, en su directorio de claves |

El comando muestra la huella de la raíz. Publícala donde tus usuarios puedan comprobarla sin preguntar al registro, por ejemplo en la documentación de tu proyecto.

El servidor firma cada publicación con la clave de destinos. Si alguien la roba, la clave raíz la reemplaza y los clientes aceptan el cambio. Si se pierde o se roba la clave raíz, cada cliente tiene que confiar a mano en una raíz nueva. Para iniciar el servidor con esa raíz, ejecuta `init-trust` con otra carpeta, deja solo los archivos nuevos en el directorio de claves del servidor y borra la carpeta `tuf` de su directorio de datos. Haz la siguiente [copia de seguridad](#backup) en una carpeta vacía.

## 2. Probarlo en tu equipo {#local}

```sh
export Registry__PublicUrl=http://localhost:5080
export Registry__DataPath=$PWD/registry-data
export Registry__KeysPath=$PWD/trust/keys
export Registry__Registration=open
export ASPNETCORE_URLS=http://localhost:5080
dotnet run --project src/Vela.Registry.Server
```

`http://localhost:5080/v3/index.json` es la dirección para `--source`. HTTP sin cifrar solo se acepta en este equipo.

El servidor ofrece la API y el sitio web de la galería es otra aplicación que la usa. Sin el sitio web, la cuenta y la clave se obtienen con dos solicitudes.

```sh
base=http://localhost:5080
request() { curl -sS -b jar -c jar -H "Origin: $base" -H "X-Vela-Request: 1" -H "Content-Type: application/json" "$base/api/v1/$1" -d "$2"; }
request auth/register '{"handle":"ana","email":"ana@example.com","password":"a long password"}'
request account/api-keys '{"name":"laptop","scopes":["push-new","push-version"],"pattern":"*","expiresInDays":30}'
```

La segunda respuesta contiene la clave en `secret`. El archivo `jar` guarda la sesión, así que bórralo al terminar.

## 3. Ejecutarlo en un servidor {#server}

Construye la imagen desde la raíz del repositorio.

```sh
docker build -f src/Vela.Registry.Server/Dockerfile -t vela-registry .
```

El contenedor escucha en el puerto 8080 con el usuario 1654 y no incluye una consola. Copia `trust/keys` al servidor y permite que ese usuario lo lea.

```sh
sudo chown -R 1654:1654 keys && sudo chmod -R u=rX,go= keys
docker network create --subnet 172.30.0.0/24 --ip-range 172.30.0.128/25 registry
docker run -d --name registry --network registry --restart unless-stopped \
  --read-only --cap-drop ALL --security-opt no-new-privileges \
  --log-opt max-size=50m --log-opt max-file=5 \
  -v registry-data:/data -v "$PWD/keys:/keys:ro" \
  -e Registry__PublicUrl=https://packages.example \
  -e Registry__TrustedProxies=172.30.0.0/24 \
  vela-registry
```

Coloca un proxy inverso con HTTPS en la misma red y no publiques el puerto 8080, porque el servidor cree la dirección y el protocolo que indican los equipos de `TrustedProxies`. El proxy debe enviar `X-Forwarded-For` y `X-Forwarded-Proto`. Con Caddy basta lo siguiente.

```text
packages.example {
    reverse_proxy registry:8080
}
```

El servidor envía sus propias [cabeceras de seguridad](/es/registry-security#headers), así que no las repitas en el proxy.

Una carga puede durar diez minutos. Si limitas en el proxy el tiempo para recibir el contenido, como con `read_body` en las opciones `servers` de Caddy, usa un valor mayor. Limita también la memoria del contenedor. Bastan 640 MB con los ajustes predeterminados.

Crea la primera cuenta de administración. El comando lee la contraseña de su entrada, por lo que no queda en el historial de la consola.

```sh
read -rs password && printf '%s\n' "$password" | docker exec -i registry /app/vela-registry create-admin ana ana@example.com
```

El registro de cuentas está cerrado de forma predeterminada. `Registry__Registration=open` permite que cualquiera cree una. Los [ajustes](/es/registry-security#configuration) son variables de entorno.

### Cifrar la conexión del proxy {#internal-https}

En el ejemplo, solo los contenedores de una red de Docker pueden ver el tráfico entre el proxy y el servidor. Si otros equipos o programas comparten esa red, o el proxy está en otro equipo, usa HTTPS también ahí, porque por ella viajan las contraseñas. Crea un certificado para el nombre `registry`.

```sh
mkdir tls
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -noenc -days 365 \
  -subj /CN=registry -addext subjectAltName=DNS:registry \
  -keyout tls/registry.key -out tls/registry.pem
cp tls/registry.pem registry.pem
sudo chown -R 1654:1654 tls && sudo chmod -R u=rX,go= tls
```

Añade estas opciones a `docker run`.

```sh
  -v "$PWD/tls:/tls:ro" \
  -e ASPNETCORE_HTTPS_PORTS=8443 \
  -e Kestrel__Certificates__Default__Path=/tls/registry.pem \
  -e Kestrel__Certificates__Default__KeyPath=/tls/registry.key \
```

Entrega a Caddy el archivo `registry.pem` para que solo acepte este servidor.

```text
packages.example {
    reverse_proxy https://registry:8443 {
        transport http {
            tls_trust_pool file /etc/caddy/registry.pem
        }
    }
}
```

El puerto 8080 sigue respondiendo sin cifrar para `healthcheck`, así que no lo publiques. Reemplaza el certificado antes de que pasen los 365 días y reinicia los dos.

El cifrado no dice quién se conecta. El servidor cree la dirección que indica un proxy de confianza, así que `Registry__TrustedProxies` debe tener solo la dirección del proxy cuando hay algo más en la red. Si no, ese otro equipo elige una dirección para cada intento, y los límites de contraseñas incorrectas no lo detienen. En la red del ejemplo, inicia Caddy con `--ip 172.30.0.2` y usa `Registry__TrustedProxies=172.30.0.2`. Docker da a los demás contenedores una dirección de `--ip-range`, así que ninguno recibe esa. Una red sin esta opción puede dársela a otro contenedor, así que [guarda el registro de eventos](#upgrade) de sus contenedores, quítalos junto con la red y créalos de nuevo.

Si el proxy está en otro equipo, sigue estos pasos.

1. Publica el puerto en la dirección privada de este equipo con `-p 10.0.0.5:8443:8443`.
2. Pon la dirección del proxy en `Registry__TrustedProxies`. En Caddy, usa `reverse_proxy https://10.0.0.5:8443` y añade `tls_server_name registry` debajo de `tls_trust_pool`.
3. Permite que solo el proxy llegue al puerto, con el firewall de tu red o de tu proveedor. `-p` elige la dirección que escucha, no quién se conecta, y las reglas de `ufw` no se aplican a los puertos que publica Docker. Las reglas para un solo equipo van en la [cadena `DOCKER-USER`](https://docs.docker.com/engine/network/firewall-iptables/).

## 4. O exportar una fuente estática {#static}

Reúne los archivos `.vpkg` en una carpeta y expórtalos.

```sh
vela-registry export-static --packages packages --out site/v3 \
  --public-url https://example.github.io/packages/v3/ --keys trust/keys
```

`--public-url` es la dirección de la carpeta que contendrá `index.json` y puede estar debajo de otra ruta. El comando comprueba cada paquete igual que el servidor y se detiene si uno no es válido. Reemplaza por completo una exportación anterior y rechaza cualquier otra carpeta que no esté vacía. Conserva las raíces de la exportación anterior y rechaza otra raíz con el número de una de ellas, porque los clientes no la aceptarían. En una carpeta vacía no puede compararlas, así que conserva todos los `N.root.json` en `trust/keys`.

`add`, `restore` y `search` funcionan con el resultado. `push` responde que el registro es de solo lectura.

La firma dura 90 días o lo que indique `--expires-days`. Exporta otra vez antes de ese plazo, por ejemplo con una tarea programada de CI. Esa tarea necesita la clave de destinos como secreto, así que crea claves aparte para la fuente estática. Un secreto robado de CI no debe poder firmar en nombre de tu servidor. Sin `--keys` la fuente queda sin firma y cada usuario tiene que aceptarlo con `VELA_ALLOW_UNSIGNED=1`.

## 5. Mantenerlo {#operations}

### Copias de seguridad {#backup}

```sh
docker run --rm --volumes-from registry -v "$PWD/backup:/backup" vela-registry backup /backup
```

La copia es coherente aunque el servidor esté en uso y la siguiente solo agrega los archivos nuevos. El usuario 1654 debe poder escribir en la carpeta de destino. Lleva la copia a otra máquina. Contiene resúmenes de contraseñas y correos electrónicos, pero no las claves de firma, que debes guardar aparte.

Para restaurarla, detén el servidor, coloca la copia en un directorio de datos vacío y vuelve a iniciarlo. El directorio de claves necesita todos los `N.root.json` de `trust/keys`, porque la copia puede ser anterior a la última raíz. Al arrancar firma el estado restaurado y los clientes lo aceptan.

### Actualizar el servidor {#upgrade}

::: warning Haz una copia antes de cada actualización
Una versión nueva puede cambiar la base de datos al arrancar. Después, una versión anterior se niega a abrirla con el mensaje `The registry database was written by a newer version of vela-registry.` La copia es la única forma de volver atrás.
:::

1. Haz una copia y comprueba que el comando termina sin errores.
2. Detén el servidor e inicia la versión nueva con el mismo directorio de datos.
3. Ejecuta `healthcheck` y restaura un paquete desde un proyecto.

Para volver atrás, detén el servidor y restaura la copia con la versión anterior. Se pierde todo lo que se publicó después de la copia, así que comprueba pronto la actualización.

La imagen también contiene .NET y partes de Ubuntu, que tienen sus propias actualizaciones de seguridad. Vuelve a construirla cada mes, aunque el registro no tenga una versión nueva. `--pull` trae las imágenes base más recientes.

```sh
docker build --pull -f src/Vela.Registry.Server/Dockerfile -t vela-registry .
```

El contenedor en marcha sigue con la imagen anterior. Detenlo, guarda su registro de eventos y quítalo. Docker borra ese registro con el contenedor.

```sh
docker stop registry
docker logs registry > "registry-$(date +%F-%H%M%S).log" 2>&1 && docker rm registry
```

Después repite el comando `docker run`. Los datos están en el volumen `registry-data`.

### Renovar la raíz {#renew}

Una raíz dura un año. El servidor avisa en su registro de eventos 60 días antes de que caduque. En el equipo que tiene la clave sin conexión ejecuta lo siguiente.

```sh
vela-registry renew-trust --dir trust
```

Copia al servidor los archivos que nombra el comando y reinícialo. Los clientes siguen la rotación sin hacer nada y la huella que publicaste antes sigue sirviendo, porque la clave anterior firma la raíz nueva. `--new-targets-key` también reemplaza la clave de destinos. Úsalo si el servidor pudo haber sido comprometido. Ninguna raíz posterior puede volver a nombrar la clave de destinos reemplazada. Si el comando se interrumpe, ejecútalo otra vez y copia después también `targets.key.pem`.

La carpeta `tuf` del directorio de datos tiene todas las raíces que publicó el servidor. Si en `trust/keys` falta alguna, cópiala de allí, junto con el `targets.key.pem` del servidor, antes de ejecutar el comando. Los clientes rechazan otra raíz con el mismo número y el servidor no arranca con ella.

`--new-root-key` reemplaza la clave raíz, por ejemplo cuando la van a guardar otras personas. La clave anterior firma la raíz nueva por última vez y queda en `offline` como `root.key.pem.old`. Añade la nueva a tu copia de seguridad y borra de allí la anterior solo cuando el servidor haya arrancado con la raíz nueva. Si otra persona tiene la clave anterior, esto no basta, porque puede firmar otra raíz para los clientes que no han visto la tuya. Publica la huella nueva y pide a todos que confíen otra vez en el registro con ella.

### Vigilar el registro de eventos {#log}

`docker logs registry` muestra el [registro de seguridad](/es/registry-security#security-log), es decir, cuándo y desde qué dirección alguien inició sesión, publicó o cambió una cuenta, y qué se rechazó. Muchas líneas `refused code=invalid_credentials` de una misma cuenta indican que alguien intenta adivinar su contraseña. Para un programa que recoja tus registros, `Logging__Console__FormatterName=json` escribe cada suceso en una línea JSON. El ejemplo conserva los últimos 250 MB. Las líneas contienen nombres y direcciones de personas, así que decide quién puede leerlas y cuánto tiempo las guardas.

Si alguien ha entrado en una cuenta, `reset-password` cierra sus sesiones, borra sus claves de API y rechaza sus solicitudes en curso. `disable-account` cierra la cuenta y además quita lo que publicó.

### Otros comandos {#commands}

| Comando | Uso |
| --- | --- |
| `import DIR [--owner HANDLE]` | Publica una carpeta de archivos `.vpkg` y `.vlpkg` antiguos |
| `reset-password HANDLE [--disable-two-factor]` | Cambia la contraseña por la que lee de la entrada, cierra las sesiones y borra las claves de API |
| `set-limits HANDLE [--versions-per-day N] [--new-packages-per-day N] [--bytes-per-day N] [--total-bytes N] [--defaults]` | Muestra los [límites de una cuenta](/es/registry-security#quotas) o cambia los que indiques |
| `remove-version NAME VERSION [--reason TEXT] [--yes]` | [Quita](/es/registry-security#removal) una versión. Sin `--yes` solo dice lo que haría |
| `remove-package NAME [--reason TEXT] [--yes]` | Quita un paquete y bloquea su nombre |
| `disable-account HANDLE [--reason TEXT] [--yes]` | Cierra una cuenta y quita lo que publicó |
| `audit` | Muestra lo que cambiaron estos comandos y `create-admin`, con sus motivos. No incluye `import` |
| `healthcheck` | Termina con 0 cuando el servidor responde. La imagen lo utiliza |

### Tamaño y velocidad {#capacity}

Con 5000 paquetes y 10 000 versiones, limitado a 4 CPU en un contenedor Linux y con 16 clientes, el servidor atiende por segundo unas 2100 búsquedas de texto, 27 000 páginas de paquete y 18 000 descargas pequeñas, con 143 MB de memoria. Una publicación tarda unos 30 ms. Firma la lista de todas las versiones, así que tarda más cuando el registro crece, pero las demás escrituras no esperan por ello. La lista ocupa 1,4 MB, o 0,5 MB comprimida, y cada restauración la descarga. `benchmarks/Vela.Registry.Benchmarks` repite las mediciones de lectura en tu máquina.
