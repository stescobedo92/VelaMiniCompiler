---
title: "Interfaz de escritorio"
description: "Crea formularios, paneles, árboles, diálogos y temporizadores con Avalonia."
---

# Interfaz de escritorio

[Ejecuta los programas de controles y ventanas](../examples/desktop).

Consulta los [destinos de aplicaciones y firmware](/es/overview/platforms) para probar escritorio, navegador, Android, Multiboot y ATmega2560 con la CLI local.

La importación `vela.core.gui` enlaza `Vela.Ui.Runtime`. El adaptador usa Avalonia y el programa Vela trabaja con identificadores opacos `GuiForm` y `GuiControl`.

```vela
include vela.core.gui as gui;

fn main() -> Int {
    let form = gui.create_form_layout("Demo", 420, 320, "column");
    let box = gui.add_textbox(form, "Ada", 0, 0, 200, 28);
    let button = gui.add_button(form, "Say hi", 0, 0, 100, 32);
    gui.on_click(button, fn() -> Void {
        gui.show_message("Hello", gui.get_text(box));
    });
    return gui.run(form);
}
```

## Formularios y controles básicos {#forms-and-basic-controls}

- Formularios mediante `create_form`, `create_form_layout` con `column`, `row` o `grid`, `show`, `show_owned`, `run`, `process_events`, `is_open` y `close`.
- Controles mediante `add_label`, `add_button`, `add_textbox`, `add_textarea`, `add_checkbox`, `add_radio`, `add_progress`, `add_slider`, `add_numeric`, `add_combo`, `add_list`, `add_grid` y `add_separator`.
- Eventos mediante `on_click`, `on_text_changed`, `on_checked_changed` y `on_value_changed`.
- Menús y archivos mediante `add_menu_item`, `open_file` y `save_file`.

Los parámetros `x` e `y` mantienen la compatibilidad. En disposiciones de flujo o pila, el contenedor calcula las posiciones. Para coordenadas absolutas usa un panel `canvas` con `set_bounds`.

## Contenedores {#layout-containers}
Los paneles y grupos admiten controles hijos. Crea el control y pásalo al contenedor con `panel_add`.

```vela
let page = gui.add_panel(form, "column", 8, 0, 0, 640, 320);
let title = gui.add_label(form, "Editor", 0, 0);
let editor = gui.add_textarea(form, "", 0, 0, 620, 220);
gui.panel_add(page, title);
gui.panel_add(page, editor);
```

| Diseño | Comportamiento |
| --- | --- |
| `column` | Pila vertical con separación |
| `row` | Pila horizontal con separación |
| `wrap` o `grid` | Flujo con salto de línea |
| `dock` | `set_dock` acepta `top`, `bottom`, `left`, `right` y `fill`. El último control ocupa el espacio restante. |
| `canvas` | Posición explícita mediante `set_bounds` |

`add_groupbox` crea un borde con título y un contenedor vertical. Al cambiar de contenedor, el control se mueve y conserva un único padre. Se rechazan los ciclos y los movimientos entre formularios.

## Pestañas {#tabs}

```vela
let tabs = gui.add_tabs(form, 0, 0, 680, 380);
gui.tabs_add(tabs, "Editor", editor_page);
gui.tabs_add(tabs, "Settings", settings_page);
gui.on_tab_changed(tabs, fn(index: Int) -> Void {
    gui.set_text(status, "Tab selected");
});
print(gui.tabs_selected(tabs));
```

Usa `tabs_select(tabs, index)` para cambiar de pestaña desde el código. Organiza su contenido en paneles o grupos.

## TreeView
Las rutas con barras identifican los nodos del árbol.

```vela
let tree = gui.add_tree(form, 0, 0, 260, 320);
gui.tree_add(tree, "src/main.vela");
gui.tree_add(tree, "src/lib.vela");
gui.tree_add(tree, "docs/index.md");
gui.tree_expand(tree, "src");
gui.on_tree_selected(tree, fn(path: Text) -> Void {
    gui.set_text(status, path);
});
```

`tree_add` crea los nodos intermedios. `tree_select`, `tree_selected`, `tree_remove` y `tree_clear` trabajan con el mismo árbol. Al quitar un nodo, se eliminan sus descendientes y se limpia la selección dentro del subárbol.

## Diálogos y portapapeles {#dialogs-and-clipboard}

| Llamada | Resultado |
| --- | --- |
| `open_file(form, title)` | Ruta local seleccionada o texto vacío |
| `save_file(form, title, suggested_name)` | Ruta de destino o texto vacío |
| `open_folder(form, title)` | Directorio elegido o texto vacío |
| `confirm(form, title, message)` | Confirmación modal de sí o no. Devuelve `false` sin pantalla. |
| `clipboard_set(form, text)` y `clipboard_get(form)` | Portapapeles del sistema o memoria del formulario en modo sin pantalla |

Trata la cancelación como un resultado normal. En pruebas sin pantalla, el valor `false` evita aprobar accidentalmente acciones destructivas.

## Temporizadores e hilo de interfaz {#timers-and-ui-thread-work}
Un temporizador es un `GuiControl` sin representación visual. Requiere un inicio explícito y se detiene al cerrar el formulario.

```vela
let timer = gui.add_timer(form, 1000);
gui.on_timer_tick(timer, fn() -> Void {
    gui.set_text(status, "Autosave ready");
});
gui.timer_start(timer);
```

Usa `timer_stop`, `timer_is_running` y `timer_set_interval` para controlarlo. Desde tareas de fondo, envía las actualizaciones al hilo de interfaz.

```vela
gui.begin_invoke(form, fn() -> Void {
    gui.set_text(status, "Download complete");
});
```

`invoke` espera a que termine la acción y `begin_invoke` la encola. Sin pantalla ambas la ejecutan de inmediato.

## Estilo y ubicación {#styling-and-placement}

- `focus(control)` mueve el foco del teclado.
- `set_tooltip(control, text)` muestra ayuda al pasar el cursor.
- `set_bounds(control, x, y, width, height)` cambia el tamaño y, en un canvas, la posición.
- `set_margin(control, left, top, right, bottom)` ajusta los márgenes.
- `set_font_size`, `set_foreground` y `set_background` admiten tamaños y colores de Avalonia como `"#2563EB"`.
- `set_enabled` y `set_visible` funcionan también en contenedores.

## Modo sin pantalla {#headless-mode}
Con `VELA_UI_HEADLESS=1` se ejecutan en memoria los contenedores, pestañas, rutas del árbol, temporizadores, portapapeles, eventos y cambios de texto y valor. Los diálogos de archivos devuelven rutas vacías y las confirmaciones devuelven `false`.

El [ejemplo completo](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/examples/ui-workspace.vela) reúne todos estos controles en una ventana.
