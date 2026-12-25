# vela.core.gui

Desktop windows, controls and dialogs.

```vela
include vela.core.gui as gui;

fn main() -> Int {
    let form = gui.create_form("Greeting", 320, 160);
    let button = gui.add_button(form, "Say hello", 20, 20, 120, 32);
    gui.on_click(button, fn() -> Void {
        gui.set_text(button, "Hello!");
    });
    gui.show(form);
    return 0;
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `gui.show_message(Text, Text) -> Void` |
| `gui.prompt(Text, Text, Text) -> Text` |
| `gui.create_form(Text, Int, Int) -> GuiForm` |
| `gui.add_label(GuiForm, Text, Int, Int) -> GuiControl` |
| `gui.add_button(GuiForm, Text, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_textbox(GuiForm, Text, Int, Int, Int, Int) -> GuiControl` |
| `gui.show(GuiForm) -> Void` |
| `gui.show_owned(GuiForm, GuiForm) -> Void` |
| `gui.process_events(GuiForm) -> Void` |
| `gui.is_open(GuiForm) -> Bool` |
| `gui.close(GuiForm) -> Void` |
| `gui.set_text(GuiControl, Text) -> Void` |
| `gui.get_text(GuiControl) -> Text` |
| `gui.was_clicked(GuiControl) -> Bool` |
| `gui.run(GuiForm) -> Int` |
| `gui.create_form_layout(Text, Int, Int, Text) -> GuiForm` |
| `gui.add_checkbox(GuiForm, Text, Int, Int) -> GuiControl` |
| `gui.add_progress(GuiForm, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_combo(GuiForm, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_list(GuiForm, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_grid(GuiForm, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_slider(GuiForm, Int, Int, Int, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_textarea(GuiForm, Text, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_numeric(GuiForm, Int, Int, Int, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_radio(GuiForm, Text, Int, Int) -> GuiControl` |
| `gui.add_separator(GuiForm, Int, Int, Int) -> GuiControl` |
| `gui.get_value(GuiControl) -> Int` |
| `gui.set_value(GuiControl, Int) -> Void` |
| `gui.open_file(GuiForm, Text) -> Text` |
| `gui.save_file(GuiForm, Text, Text) -> Text` |
| `gui.combo_add(GuiControl, Text) -> Void` |
| `gui.combo_selected(GuiControl) -> Text` |
| `gui.list_add(GuiControl, Text) -> Void` |
| `gui.list_clear(GuiControl) -> Void` |
| `gui.list_selected(GuiControl) -> Text` |
| `gui.grid_add_row(GuiControl, Text) -> Void` |
| `gui.grid_clear(GuiControl) -> Void` |
| `gui.is_checked(GuiControl) -> Bool` |
| `gui.set_checked(GuiControl, Bool) -> Void` |
| `gui.set_progress(GuiControl, Int) -> Void` |
| `gui.set_enabled(GuiControl, Bool) -> Void` |
| `gui.set_visible(GuiControl, Bool) -> Void` |
| `gui.add_panel(GuiForm, Text, Int, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_groupbox(GuiForm, Text, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_tabs(GuiForm, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_tree(GuiForm, Int, Int, Int, Int) -> GuiControl` |
| `gui.add_timer(GuiForm, Int) -> GuiControl` |
| `gui.panel_add(GuiControl, GuiControl) -> Void` |
| `gui.set_dock(GuiControl, Text) -> Void` |
| `gui.tabs_add(GuiControl, Text, GuiControl) -> Void` |
| `gui.tabs_selected(GuiControl) -> Int` |
| `gui.tabs_select(GuiControl, Int) -> Bool` |
| `gui.tree_add(GuiControl, Text) -> Void` |
| `gui.tree_remove(GuiControl, Text) -> Bool` |
| `gui.tree_expand(GuiControl, Text) -> Bool` |
| `gui.tree_select(GuiControl, Text) -> Bool` |
| `gui.tree_selected(GuiControl) -> Text` |
| `gui.tree_clear(GuiControl) -> Void` |
| `gui.timer_start(GuiControl) -> Void` |
| `gui.timer_stop(GuiControl) -> Void` |
| `gui.timer_is_running(GuiControl) -> Bool` |
| `gui.timer_set_interval(GuiControl, Int) -> Void` |
| `gui.open_folder(GuiForm, Text) -> Text` |
| `gui.confirm(GuiForm, Text, Text) -> Bool` |
| `gui.clipboard_set(GuiForm, Text) -> Void` |
| `gui.clipboard_get(GuiForm) -> Text` |
| `gui.invoke(GuiForm, fn() -> Void) -> Void` |
| `gui.begin_invoke(GuiForm, fn() -> Void) -> Void` |
| `gui.focus(GuiControl) -> Void` |
| `gui.set_tooltip(GuiControl, Text) -> Void` |
| `gui.set_bounds(GuiControl, Int, Int, Int, Int) -> Void` |
| `gui.set_margin(GuiControl, Int, Int, Int, Int) -> Void` |
| `gui.set_font_size(GuiControl, Int) -> Void` |
| `gui.set_foreground(GuiControl, Text) -> Void` |
| `gui.set_background(GuiControl, Text) -> Void` |

The guide explains the arguments of these functions: `gui.run_hello_form`, `gui.run_counter_app`, `gui.on_click`, `gui.on_text_changed`, `gui.on_checked_changed`, `gui.on_value_changed`, `gui.add_menu_item`, `gui.on_tab_changed`, `gui.on_tree_selected`, `gui.on_timer_tick`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/gui.html).
