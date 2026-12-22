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

Para alojar REST, GraphQL o gRPC usa módulos del núcleo como `vela.core.http`.

## Dependencias de registro {#registry-dependencies}
Un registro de bibliotecas `.vlpkg` puede ser una carpeta local o un servidor propio.

```toml
[dependencies]
acme.math = { version = "^1.0.0", source = "https://registry.example/" }
```

Puedes administrar las declaraciones desde la terminal.

```powershell
vela package search math --source https://registry.example/
vela package add acme.math@^1.0.0 . --source https://registry.example/
vela package outdated .
vela package update .
vela package update acme.math --version ^2.0.0
vela package remove acme.math .
```

`add` restaura en `~/.vela/cache` o `VELA_CACHE_DIR` y actualiza `vela.lock`. La compilación usa la caché y rechaza copias sin verificar para el origen HTTP(S) declarado. Los metadatos firmados de destinos determinan las versiones de confianza con independencia de los resultados de `search`.

En la convención clásica, el último segmento del paquete es el prefijo de las funciones. Si `acme.math` declara `fn math_answer(...)`, los consumidores llaman a `math.answer(...)` mediante su alias.

## Registros firmados {#signed-registries}
La restauración comprueba los metadatos TUF de `tuf/root.json` y `tuf/targets.json`. Para establecer la confianza proporciona una raíz por un canal independiente autenticado con `--trusted-root` en `vela package restore` o con `VELA_TUF_ROOT` para todos los orígenes. Las raíces fijadas se guardan en `~/.vela/trust` o en `VELA_TRUST_DIR`.

```powershell
vela package restore acme.math --version '^1.0.0' --source https://registry.example/ --trusted-root ./trusted-root.json
```

Después de fijar la raíz se comprueba la rotación de claves y la integridad de los archivos. Se rechazan retrocesos de versión y paquetes dañados.

- La confianza en el primer uso requiere `VELA_TRUST_ON_FIRST_USE=1`. En HTTP sin cifrar fuera de la interfaz local también requiere aceptar el riesgo mediante `VELA_ALLOW_INSECURE_TOFU=1`.
- Para orígenes sin metadatos TUF se exige `--allow-unsigned` o `VELA_ALLOW_UNSIGNED=1`. Esta excepción no rebaja una confianza ya fijada. Las copias conservan el origen sin firma y vuelven a exigir la misma autorización.
- El protocolo implementa los roles raíz y destinos. Quedan fuera la instantánea, la marca temporal y las delegaciones completas de TUF.
- **Selección de versión.** En un registro firmado se elige el destino verificado `<nombre>/<versión>/package.vlpkg` más reciente del intervalo. `packages/<nombre>/index.json` solo interviene al admitir expresamente registros sin firma.
- **Rotación.** Según la sección 5.3 de TUF, `tuf/root.json` representa la raíz más reciente y cada versión se publica como `tuf/<versión>.root.json`. El cliente recorre las versiones consecutivas desde N+1. Cada paso exige los umbrales de firmas anterior y nuevo. El recorrido se detiene en el primer hueco y se limita a 64 pasos. Las raíces intermedias pueden haber caducado. La final debe estar vigente y se fija. Con un único `root.json` solo se admite una rotación por paso.

Consulta la [CLI](/es/reference/cli), la [seguridad del registro](/es/registry-security) y el ejemplo local firmado `examples/registry-dogfood`.
