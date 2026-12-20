---
title: "Formulario de escritorio"
description: "Crea una ventana con Avalonia y compruébala sin pantalla."
---

# Formulario de escritorio

El programa `examples/ui-hello-form.vela` importa `vela.core.gui` para enlazar Avalonia en la aplicación publicada.

```vela
include vela.core.gui as gui;

fn main() -> Int {
    return gui.run_hello_form(
        "Hello Form",
        "Greeting",
        "Message",
        "Hello World",
        "Show"
    );
}
```

```powershell
vela run ui-hello-form.vela
```

Para integración continua o equipos sin pantalla, valida el árbol de controles sin abrir una ventana.

```powershell
$env:VELA_UI_HEADLESS = '1'
vela run ui-hello-form.vela
```

Puedes explorar otros controles en el repositorio.

- `examples/ui-components.vela` muestra controles y funciones de respuesta.
- `examples/ui-counter-desk.vela` conserva el estado de un contador.
- `examples/ui-rich-controls.vela` usa controles deslizantes, texto multilínea, números y opciones.
- `examples/ui-studio.vela` integra menús, diálogos, listas y cuadrículas.

La [guía de interfaz gráfica](/es/guides/gui) describe los controles y cómo se aísla el adaptador de las aplicaciones sin interfaz.

Siguiente paso · [Consumir una biblioteca nativa desde C](/es/examples/native-library).
