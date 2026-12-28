# vela.core.app

One application for the web, Android and the desktop.

```vela
include vela.core.app as app;

enum Action {
    Add,
}

fn update(count: Int, action: Action) -> Int {
    match action {
        case Add { return count + 1; }
    }
}

fn view(count: Int) -> View<Action> {
    return app.column([app.heading("Count: ${count}"), app.button("Add", Action.Add)]);
}

fn main() -> Int {
    return app.run(0, update, view);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.14.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `app.heading(Text) -> View` |
| `app.text(Text) -> View` |
| `app.image(Text, Text) -> View` |
| `app.link(Text, Text) -> View` |
| `app.divider() -> View` |
| `app.progress(Int) -> View` |
| `app.empty() -> View` |
| `app.platform() -> Text` |
| `app.is_online() -> Bool` |
| `app.load(Text) -> Option<Text>` |
| `app.save(Text, Text) -> Bool` |
| `app.remove(Text) -> Bool` |

The guide explains the arguments of these functions: `app.column`, `app.row`, `app.card`, `app.virtual_list`, `app.memo`, `app.lazy`, `app.screen`, `app.button`, `app.input`, `app.check`, `app.select`, `app.run`, `app.test`, `app.request_async`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/apps.html).
