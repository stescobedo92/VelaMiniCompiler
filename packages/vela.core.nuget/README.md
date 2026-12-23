# vela.core.nuget

Call a static method of a .NET package.

```vela
include vela.core.nuget as nuget;

// vela.toml needs the package under [nuget], and "vela nuget-lock" fixes its version.
fn plural(word: Text) -> Text {
    return nuget.call<Text>("Humanizer.Core", "Humanizer.InflectorExtensions.Pluralize", word, true);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.8.1 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `nuget.call<T>(package: Text, method: Text, arguments...) -> T` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/native-targets.html#managed).
