# vela.core.yaml

Read YAML into records, lists and maps.

```vela
include vela.core.yaml as yaml;

record Service {
    name: Text;
    replicas: Int;
}

fn main() -> Void {
    let service = yaml.deserialize<Service>("name: api\nreplicas: 2\n");
    if service.has_value {
        print(service.value.replicas);
    }
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `yaml.get_path(Text, Text) -> Option<Text>` |
| `yaml.get(Text, Text) -> Option<Text>` |

The guide explains the arguments of these functions: `yaml.deserialize`, `yaml.deserialize_all`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html).
