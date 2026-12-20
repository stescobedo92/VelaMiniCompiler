---
title: Desktop GUI form
description: A one-window Avalonia form, plus the headless mode CI uses to smoke-test it.
---

# Desktop GUI form

From `examples/ui-hello-form.vela`. The GUI runtime is an opt-in adapter:
including `vela.core.gui` is what links Avalonia into the published program.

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

For CI and other headless smoke runs, the same program validates its widget
tree without opening a window:

```powershell
$env:VELA_UI_HEADLESS = '1'
vela run ui-hello-form.vela
```

Where to go from here:

- `examples/ui-components.vela` — individual controls and callbacks.
- `examples/ui-counter-desk.vela` — stateful counter with layout.
- `examples/ui-rich-controls.vela` — slider, textarea, numeric, radio.
- `examples/ui-studio.vela` — the full studio: menus, dialogs, lists, grids.

The [GUI guide](/guides/gui) documents the control surface and the adapter
isolation rules that keep GUI code out of non-GUI binaries.

Next: [a native library called from C](/examples/native-library).
