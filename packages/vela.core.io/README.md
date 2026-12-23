# vela.core.io

Files and directories.

```vela
include vela.core.io as io;

fn main() -> Void {
    let path = io.combine(io.temporary_directory(), "note.txt");
    io.write_text(path, "first line");
    print(io.read_text(path));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.8.1 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `io.exists(Text) -> Bool` |
| `io.directory_exists(Text) -> Bool` |
| `io.read_text(Text) -> Text` |
| `io.write_text(Text, Text) -> Void` |
| `io.append_text(Text, Text) -> Void` |
| `io.read_lines(Text) -> Array<Text>` |
| `io.write_lines(Text, List<Text>) -> Void` |
| `io.delete_file(Text) -> Void` |
| `io.copy_file(Text, Text, Bool) -> Void` |
| `io.move_file(Text, Text, Bool) -> Void` |
| `io.file_size(Text) -> Long` |
| `io.create_directory(Text) -> Void` |
| `io.delete_directory(Text, Bool) -> Void` |
| `io.list_files(Text) -> Array<Text>` |
| `io.list_directories(Text) -> Array<Text>` |
| `io.combine(Text, Text) -> Text` |
| `io.file_name(Text) -> Text` |
| `io.extension(Text) -> Text` |
| `io.full_path(Text) -> Text` |
| `io.temporary_file() -> Text` |
| `io.temporary_directory() -> Text` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/files-and-processes.html#process).
