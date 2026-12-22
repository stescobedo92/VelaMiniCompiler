---
title: Desktop GUI
description: Avalonia-backed vela.core.gui forms, layout containers, tabs, trees, dialogs, clipboard, timers, and UI-thread dispatch.
---

# Desktop GUI

[Run the desktop controls and workspace programs](../examples/desktop).

See [application and firmware targets](/overview/platforms) for desktop, browser, Android, Multiboot and ATmega2560 examples using the local CLI.

Importing `vela.core.gui` links `Vela.Ui.Runtime` into the generated project. The runtime uses Avalonia, while Vela code works with opaque `GuiForm` and `GuiControl` handles.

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

## Forms and basic controls

Forms: `create_form`, `create_form_layout(..., "column"|"row"|"grid")`, `show`, `show_owned`, `run`, `process_events`, `is_open`, and `close`.

Widgets: `add_label`, `add_button`, `add_textbox`, `add_textarea`, `add_checkbox`, `add_radio`, `add_progress`, `add_slider`, `add_numeric`, `add_combo`, `add_list`, `add_grid`, and `add_separator`.

Callbacks: `on_click`, `on_text_changed`, `on_checked_changed`, and `on_value_changed`.

Menus and files: `add_menu_item`, `open_file`, and `save_file`.

Existing `x` and `y` factory arguments preserve the established API. In stack/wrap layouts they are not absolute coordinates; use a `canvas` panel plus `set_bounds` when a control needs an explicit position.

## Layout containers

Panels and group boxes are controls that can own other controls. Create the child normally, then move it with `panel_add`:

```vela
let page = gui.add_panel(form, "column", 8, 0, 0, 640, 320);
let title = gui.add_label(form, "Editor", 0, 0);
let editor = gui.add_textarea(form, "", 0, 0, 620, 220);
gui.panel_add(page, title);
gui.panel_add(page, editor);
```

Supported panel layouts are:

| Layout | Behavior |
| --- | --- |
| `column` | Vertical stack with spacing |
| `row` | Horizontal stack with spacing |
| `wrap` / `grid` | Wrapping flow |
| `dock` | Dock children with `set_dock(child, "top"|"bottom"|"left"|"right"|"fill")`; the last child fills remaining space |
| `canvas` | Explicit positions through `set_bounds` |

`add_groupbox` creates a titled border whose inner area is a vertical container. A control has one logical parent at a time: attaching it to a new container moves it. Cross-form moves and container cycles throw instead of corrupting the visual tree.

## Tabs

```vela
let tabs = gui.add_tabs(form, 0, 0, 680, 380);
gui.tabs_add(tabs, "Editor", editor_page);
gui.tabs_add(tabs, "Settings", settings_page);
gui.on_tab_changed(tabs, fn(index: Int) -> Void {
    gui.set_text(status, "Tab selected");
});
print(gui.tabs_selected(tabs));
```

Use `tabs_select(tabs, index)` for programmatic navigation. Tab content is typically a panel or group box containing the page's controls.

## TreeView

Tree nodes are addressed by slash-separated paths, which keeps the Vela API free of a separate node handle type:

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

`tree_add` creates intermediate nodes. `tree_select`, `tree_selected`, `tree_remove`, and `tree_clear` all use the same path format. Removing a node removes its descendants and clears a selection inside the removed subtree.

## Dialogs and clipboard

| Call | Behavior |
| --- | --- |
| `open_file(form, title)` | Returns one selected local path or empty text |
| `save_file(form, title, suggested_name)` | Returns the destination path or empty text |
| `open_folder(form, title)` | Returns one selected directory or empty text |
| `confirm(form, title, message)` | Modal Yes/No dialog; returns `false` in headless mode |
| `clipboard_set(form, text)` / `clipboard_get(form)` | System clipboard, or a per-form in-memory clipboard while headless |

Treat a cancelled dialog as normal control flow. For destructive actions, the headless `confirm` default is intentionally `false`, so automated smoke runs cannot approve an operation by accident.

## Timers and UI-thread work

Timers are non-visual `GuiControl` components. They do not start automatically, and closing a form stops its timers.

```vela
let timer = gui.add_timer(form, 1000);
gui.on_timer_tick(timer, fn() -> Void {
    gui.set_text(status, "Autosave ready");
});
gui.timer_start(timer);
```

Use `timer_stop`, `timer_is_running`, and `timer_set_interval` to manage an active timer.

When background work needs to update controls, marshal the update to the UI thread:

```vela
gui.begin_invoke(form, fn() -> Void {
    gui.set_text(status, "Download complete");
});
```

`invoke` waits for the action to finish; `begin_invoke` queues it. In headless mode both execute the action immediately, which makes smoke tests deterministic.

## Styling and placement

- `focus(control)` moves keyboard focus.
- `set_tooltip(control, text)` adds hover help.
- `set_bounds(control, x, y, width, height)` sets size everywhere and position inside a canvas.
- `set_margin(control, left, top, right, bottom)` controls outer spacing.
- `set_font_size`, `set_foreground`, and `set_background` apply Avalonia text/brush values such as `"#2563EB"`.
- Existing `set_enabled` and `set_visible` continue to work for every handle, including containers.

## Headless mode

Set `VELA_UI_HEADLESS=1` to skip window creation in CI. Logical operations—containers, tabs, tree paths, timer registration/state, clipboard round-trips, callbacks, and text/value state—still execute against in-memory handles. Native file/folder dialogs return empty paths and confirmations return `false`.

The complete [`ui-workspace.vela`](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/examples/ui-workspace.vela) example combines tabs, panels, a group box, a tree, and a timer in one window.
