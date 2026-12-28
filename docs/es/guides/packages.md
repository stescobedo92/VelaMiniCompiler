---
title: "Paquetes"
description: "Declara dependencias locales y de registro y verifica qué versión se restaura."
---

# Paquetes

[Restaura una biblioteca desde un registro local](../examples/project-tools#packages).

Las aplicaciones importan con `include` las dependencias de código fuente declaradas en `vela.toml`.

```toml
[package]
name = "my-app"
version = "0.1.0"
kind = "application"

[dependencies]
vela.std.cli = { path = "../../../packages/vela.std.cli" }
```

La biblioteca estándar incluye estos paquetes.

- `vela.std.cli` define comandos y opciones tipados.
- `vela.std.log` registra mensajes por nivel.
- `vela.std.config` lee variables de entorno y JSON.
- `vela.std.http` proporciona un cliente HTTP/1.1 sin cifrado sobre TCP con límites de recursos.
- `vela.std.test` compara valores en las pruebas y las repite con valores generados.

Para alojar REST, GraphQL o gRPC usa módulos del núcleo como `vela.core.http`.

### Instalar los paquetes estándar {#install-standard}

::: info Desde Vela 0.8.0
`vela package trust` y `vela package source` no están en la versión 0.7.0.
:::

La [galería de paquetes](https://stescobedo92.github.io/vela-packages-io/) tiene los paquetes estándar. Confía en su clave y elígela como tu registro una vez en cada equipo. Después agrega paquetes en la carpeta de tu proyecto.

```sh
vela package trust --source https://stescobedo92.github.io/vela-packages-io/registry/v3/index.json --fingerprint fc783e36239cc84abfdf8faacfa6bd086a0c2d2ac8fe51e99afe4553651da71c
vela package source https://stescobedo92.github.io/vela-packages-io/registry/v3/index.json
vela package add vela.std.cli@^0.1.0
```

La galería tiene también una página y un paquete para cada módulo `vela.core`, con sus funciones y un ejemplo. El compilador contiene esos módulos, así que un programa los usa sin instalar nada. Un paquete nunca puede sustituirlos.

Por ahora la galería es de solo lectura. Los paquetes nuevos llegan por pull request.

## Dependencias de registro {#registry-dependencies}
Una dependencia también puede proceder de un registro, que puede ser un servidor, una fuente estática o una carpeta.

```toml
[dependencies]
acme.math = { version = "^1.0.0", source = "https://packages.example/v3/index.json" }
```

[Publicar y consumir paquetes](/es/guides/publish-packages) recorre el proceso completo y [Ejecutar un registro propio](/es/guides/run-registry) explica cómo alojar uno. `NOMBRE = "^1.0.0"`, sin origen, usa [tu registro predeterminado](/es/guides/publish-packages#source).

Puedes administrar las declaraciones desde la terminal.

```powershell
vela package search math --source https://packages.example/v3/index.json
vela package add acme.math@^1.0.0 --source https://packages.example/v3/index.json
vela package restore
vela package outdated
vela package update
vela package update acme.math --version ^2.0.0
vela package remove acme.math
```

`add` y `restore` descargan los paquetes con sus dependencias en `~/.vela/cache` o `VELA_CACHE_DIR` y escriben `vela.lock`. La compilación solo lee esa caché, usa las versiones bloqueadas y rechaza las copias sin verificar para el registro declarado, aquellas cuyo archivo no sea el que anota `vela.lock` y aquellas cuyos ficheros no sean los de ese archivo. `restore` repara esas copias. Cuando la caché tiene todo lo que anota `vela.lock`, no necesita la red, siempre que confíes en la misma raíz del registro con la que se verificaron. Si no, descarga hasta ocho paquetes a la vez. Repite una petición hasta dos veces después de una conexión que falla o que se corta a mitad de la respuesta, un HTTP 429 o un HTTP 5xx. `vela check` y `vela vet` no escriben nunca ese archivo, y ningún comando lo escribe a través de un enlace. Los resultados de `search` no determinan nunca la confianza, porque eso corresponde a la lista firmada.

En la convención clásica, el último segmento del paquete es el prefijo de las funciones. Si `acme.math` declara `fn math_answer(...)`, los consumidores llaman a `math.answer(...)` mediante su alias.

## Registros firmados {#signed-registries}
La restauración comprueba los metadatos TUF de `tuf/root.json` y `tuf/targets.json`. Para establecer la confianza indica una vez la huella de la raíz del registro. Queda fijada para ese origen en `~/.vela/trust` o en `VELA_TRUST_DIR`.

```powershell
vela package trust --source https://packages.example/v3/index.json --fingerprint 3f1c...e09a
```

También sirve un archivo de raíz con `--trusted-root` en `add`, `restore` o `update`, o con `VELA_TUF_ROOT` para todos los orígenes. La huella o el archivo deben llegar por un canal autenticado independiente del registro.

Después de fijar la raíz se comprueba la rotación de claves y la integridad de los archivos. Se rechazan retrocesos de versión y paquetes dañados.

- La confianza en el primer uso requiere `VELA_TRUST_ON_FIRST_USE=1`. En HTTP sin cifrar fuera de la interfaz local también requiere aceptar el riesgo mediante `VELA_ALLOW_INSECURE_TOFU=1`.
- Para orígenes sin metadatos TUF se exige `--allow-unsigned` o `VELA_ALLOW_UNSIGNED=1`. Esta excepción no rebaja una confianza ya fijada. Las copias conservan el origen sin firma y vuelven a exigir la misma autorización.
- El protocolo implementa los roles raíz y destinos. Quedan fuera la instantánea, la marca temporal y las delegaciones completas de TUF.
- **Selección de versión.** En un registro firmado se elige el destino verificado `<nombre>/<versión>/package.vlpkg` más reciente del intervalo. `packages/<nombre>/index.json` solo interviene al admitir expresamente registros sin firma. Una versión preliminar requiere un intervalo que nombre una y una versión oculta requiere su número exacto.
- **Rotación.** Según la sección 5.3 de TUF, `tuf/root.json` representa la raíz más reciente y cada versión se publica como `tuf/<versión>.root.json`. El cliente recorre las versiones consecutivas desde N+1. Cada paso exige los umbrales de firmas anterior y nuevo. El recorrido se detiene en el primer hueco y se limita a 64 pasos. Las raíces intermedias pueden haber caducado. La final debe estar vigente y se fija. Con un único `root.json` solo se admite una rotación por paso.

Consulta la [CLI](/es/reference/cli), la [seguridad del registro](/es/registry-security) y el ejemplo local firmado `examples/registry-dogfood`.
