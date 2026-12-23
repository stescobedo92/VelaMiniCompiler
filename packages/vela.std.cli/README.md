# vela.std.cli

Options, flags, subcommands and help for a command-line program.

```vela
include vela.std.cli as cli;

fn main() -> Void {
    let command = cli.command("greet", "Greets somebody.", "0.1.0");
    command.option("--name", "Name to greet.", default_value: "Vela", alias: "-n");

    let parsed = command.parse();
    if parsed.show_help {
        print(command.render_help());
        return;
    }
    if parsed.is_error {
        cli.print_error_and_help(command, parsed.error);
        return;
    }
    print("Hello, " + parsed.require_text("--name"));
}
```

| Function | Result |
| --- | --- |
| `cli.command(name, description, version)` | A command. Add to it with `option`, `flag` and `subcommand` |
| `command.parse()` | The values of the program's arguments, or the error and the help to show |
| `parsed.require_text`, `require_int`, `require_long`, `require_double`, `require_bool` | One value with its type |
| `cli.argument_or(index, fallback)` | One argument by position |
| `cli.has_flag(flag)` | Whether the program received a flag |
