# vela.core.xml

Read elements and attributes of XML.

```vela
include vela.core.xml as xml;

fn main() -> Void {
    let id = xml.element("<order><id>43</id></order>", "id");
    if id.has_value {
        print(id.value);
    }
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `xml.element(Text, Text) -> Option<Text>` |
| `xml.attribute(Text, Text, Text) -> Option<Text>` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html#streams).
