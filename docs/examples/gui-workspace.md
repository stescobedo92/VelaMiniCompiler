---
title: GUI workspace with tabs and a tree
description: Layout panels, a group box, tab pages, a path-addressed TreeView, and a UI timer composed in one Avalonia window.
---

# GUI workspace with tabs and a tree

From `examples/ui-workspace.vela`. Controls are created against the form, moved into containers with `panel_add`, and then the completed panels become tab pages.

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

Run it interactively:

```powershell
vela run examples/ui-workspace.vela
```

Or validate the logical widget tree without a display:

```powershell
$env:VELA_UI_HEADLESS = '1'
vela run examples/ui-workspace.vela
```

What to notice:

- A control has one logical parent, so `panel_add` moves rather than copies it.
- Tree paths double as stable identifiers in callbacks and programmatic selection.
- Timers are non-visual components and stop when the form closes.
- The status label remains on the form root, outside both tab pages.

Next: [a native library called from C](/examples/native-library).
