---
title: "Publicar y consumir un paquete"
description: "Crea una biblioteca y gestiona la dependencia desde una aplicación."
---

# Publicar y consumir un paquete

El ejercicio usa un registro local que funciona sin conexión. Los mismos comandos aceptan la dirección de un servidor. Para publicar allí la biblioteca, sigue [Publicar y consumir paquetes](/es/guides/publish-packages).

## 1. Crear la biblioteca {#_1-scaffold-the-library}

```powershell
vela new package acme.math
cd acme.math
vela test .
```

La plantilla usa el último segmento del nombre del paquete como prefijo de la función exportada. Los consumidores llaman a `math.greet(...)`.

```vela
fn math_greet(name: Text) -> Text {
    return "Hello, " + name + "!";
}
```

## 2. Buscarla y agregarla {#_2-discover-and-add-it-from-an-app}

```powershell
cd ..
vela new console demo
vela package search math --source file:///C:/registries/local
vela package add acme.math@^0.1.0 demo --source file:///C:/registries/local
```

`add` restaura la versión más reciente permitida en `~/.vela/cache`, agrega la dependencia en `demo/vela.toml` y actualiza `demo/vela.lock`.

```toml
[dependencies]
acme.math = { version = "^0.1.0", source = "file:///C:/registries/local" }
```

## 3. Consumirla {#_3-consume-it}

```vela
include acme.math as math;

fn main() -> Int {
    print(math.greet("Ada"));
    return 0;
}
```

```powershell
vela run demo
```

El resultado es `Hello, Ada!`.

## 4. Revisar actualizaciones {#_4-stay-current}

```powershell
vela package outdated demo
vela package update demo
vela package update acme.math --version ^1.0.0
vela package remove acme.math demo
```

`outdated` informa del intervalo declarado, la versión bloqueada, la más reciente permitida y la última publicada. En registros HTTP firmados, cada restauración pasa por la verificación TUF. La [guía de paquetes](/es/guides/packages) explica por qué los resultados de búsqueda no determinan la confianza.

Siguiente paso · [Formulario de escritorio](/es/examples/gui-form).
