---
title: "Ventana con pestañas y árbol"
description: "Organiza controles en paneles y responde a eventos de selección."
---

# Ventana con pestañas y árbol

En `examples/ui-workspace.vela` los controles se crean en el formulario. `panel_add` los mueve a contenedores y los paneles completos se convierten en pestañas.

```vela
include vela.core.gui as gui;

fn main() -> Int {
    let form = gui.create_form_layout("Vela workspace", 860, 560, "column");
    let tabs = gui.add_tabs(form, 0, 0, 820, 420);
    let editor_page = gui.add_panel(form, "column", 8, 0, 0, 780, 340);
    let settings_page = gui.add_groupbox(form, "Settings", 0, 0, 780, 340);
    let source_tree = gui.add_tree(form, 0, 0, 260, 220);
    let editor = gui.add_textarea(form, "fn main() -> Int { return 0; }", 0, 0, 760, 180);
    let status = gui.add_label(form, "Ready", 0, 0);
    let word_wrap = gui.add_checkbox(form, "Word wrap", 0, 0);

    gui.tree_add(source_tree, "src/main.vela");
    gui.tree_add(source_tree, "src/lib.vela");
    gui.tree_add(source_tree, "docs/index.md");
    gui.on_tree_selected(source_tree, fn(path: Text) -> Void {
        gui.set_text(status, path);
    });

    gui.panel_add(editor_page, source_tree);
    gui.panel_add(editor_page, editor);
    gui.panel_add(settings_page, word_wrap);
    gui.tabs_add(tabs, "Editor", editor_page);
    gui.tabs_add(tabs, "Settings", settings_page);

    let timer = gui.add_timer(form, 1000);
    gui.on_timer_tick(timer, fn() -> Void {
        gui.set_text(status, "Autosave ready");
    });
    gui.timer_start(timer);
    return gui.run(form);
}
```

Ejecuta el programa de forma interactiva.

```powershell
vela run examples/ui-workspace.vela
```

También puedes validar el árbol lógico sin pantalla.

```powershell
$env:VELA_UI_HEADLESS = '1'
vela run examples/ui-workspace.vela
```

- Un control tiene un único padre lógico. `panel_add` cambia ese padre y conserva el control.
- Las rutas del árbol sirven como identificadores estables en eventos y selecciones desde código.
- Los temporizadores trabajan en segundo plano y se detienen al cerrar el formulario.
- La etiqueta de estado permanece en la raíz del formulario, fuera de las dos pestañas.

Siguiente paso · [Biblioteca nativa y cliente en C](/es/examples/native-library).
